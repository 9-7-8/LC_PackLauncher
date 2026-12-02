using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace PackLauncher.Core
{
    public sealed class GitHubRateLimitException : Exception
    {
        public DateTime ResetLocal { get; }
        public GitHubRateLimitException(DateTime resetLocal)
            : base($"GitHub's limit of 60 checks an hour (per internet connection, without an account) is used up. Try again after {resetLocal:HH:mm}.")
        { ResetLocal = resetLocal; }
    }

    public sealed class HttpResult
    {
        public HttpStatusCode Status;
        public string Body;
        public string ETag;
    }

    /// <summary>
    /// All network access. HTTPS only, and only to Thunderstore and GitHub hosts: every redirect is followed by hand
    /// and checked against the same list, so nothing is ever fetched from anywhere else.
    /// </summary>
    public static class Http
    {
        static readonly HttpClient Client;

        static Http()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var handler = new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
            Client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
            Client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        }

        /// <summary>The only hosts the app talks to.</summary>
        public static readonly string[] AllowedHosts =
        {
            "thunderstore.io",                      // API, profile codes, package download links
            "gcdn.thunderstore.io", "ccdn.thunderstore.io", "cdn.thunderstore.io", // Thunderstore's download servers
            "api.github.com",                       // release lookups
            "github.com",                           // release download links
            "objects.githubusercontent.com", "release-assets.githubusercontent.com", // where GitHub sends release downloads
            "raw.githubusercontent.com",            // the pack file itself (owner/repo/pack.json)
        };

        /// <summary>
        /// https only, and the host is in AllowedHosts or in extraHosts: the extra hosts a source adds for itself
        /// (Nexus Mods' API and download servers, or the host of a direct link written in the pack).
        /// An extra entry starting with "." matches that domain's subdomains (".nexus-cdn.com").
        /// </summary>
        public static bool IsAllowed(Uri u, string[] extraHosts = null) =>
            u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && AllowedHosts.Concat(extraHosts ?? new string[0]).Any(h =>
                h.StartsWith(".") ? u.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase) && u.Host.Length > h.Length
                                  : u.Host.Equals(h, StringComparison.OrdinalIgnoreCase));

        public static void CheckHost(Uri u, string[] extraHosts = null)
        {
            if (!IsAllowed(u, extraHosts))
                throw new InvalidOperationException($"Refusing to connect to {u.Scheme}://{u.Authority}: {AppInfo.Name} only uses https to Thunderstore, GitHub and the sites the pack lists.");
        }

        /// <summary>Sends a GET, following up to 5 redirects, each checked against the allowed hosts. Caller disposes.</summary>
        static HttpResponseMessage Send(string url, string accept, string etag, HttpCompletionOption option, IDictionary<string, string> headers, string[] extraHosts)
        {
            var uri = new Uri(url);
            for (int hop = 0; hop < 6; hop++)
            {
                CheckHost(uri, extraHosts);
                var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (accept != null) req.Headers.Accept.ParseAdd(accept);
                if (etag != null && hop == 0) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
                // headers (like an API key) go only to the first host, never along a redirect
                if (headers != null && hop == 0) foreach (var h in headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
                var resp = Client.SendAsync(req, option).GetAwaiter().GetResult();
                int code = (int)resp.StatusCode;
                if (code >= 300 && code < 400 && code != 304 && resp.Headers.Location != null)
                {
                    var next = resp.Headers.Location.IsAbsoluteUri ? resp.Headers.Location : new Uri(uri, resp.Headers.Location);
                    resp.Dispose();
                    uri = next;
                    continue;
                }
                return resp;
            }
            throw new IOException("Too many redirects: " + url);
        }

        /// <summary>GET with retries for 429/5xx and network errors.</summary>
        public static HttpResult Get(string url, string accept = null, string etag = null, bool gitHubApi = false, IDictionary<string, string> headers = null, string[] extraHosts = null)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(1500 * attempt * attempt);
                try
                {
                    using (var resp = Send(url, accept, etag, HttpCompletionOption.ResponseContentRead, headers, extraHosts))
                    {
                        if (gitHubApi && (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
                            && resp.Headers.TryGetValues("X-RateLimit-Remaining", out var rem) && rem.FirstOrDefault() == "0")
                        {
                            var reset = DateTime.Now.AddHours(1);
                            if (resp.Headers.TryGetValues("X-RateLimit-Reset", out var rs) && long.TryParse(rs.FirstOrDefault(), out var epoch))
                                reset = DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime;
                            throw new GitHubRateLimitException(reset);
                        }
                        if (resp.StatusCode == HttpStatusCode.NotModified)
                            return new HttpResult { Status = resp.StatusCode, ETag = etag };
                        if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500)
                        { last = new HttpRequestException($"{(int)resp.StatusCode} {resp.ReasonPhrase} from {Safe(url)}"); continue; }
                        var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        return new HttpResult { Status = resp.StatusCode, Body = body, ETag = resp.IsSuccessStatusCode ? resp.Headers.ETag?.ToString() : null };
                    }
                }
                catch (HttpRequestException e) { last = e; }
                catch (System.Threading.Tasks.TaskCanceledException e) { last = new TimeoutException("Timed out: " + Safe(url), e); }
            }
            throw new IOException($"Could not reach {Safe(url)}: {last?.Message}", last);
        }

        /// <summary>Only zips and DLLs are ever downloaded.</summary>
        public static bool IsDownloadable(string fileName) =>
            fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

        /// <summary>A URL without its query string, for logs and messages (queries can hold download keys).</summary>
        public static string Safe(string url) { int q = url.IndexOf('?'); return q < 0 ? url : url.Substring(0, q) + "?..."; }

        /// <summary>Downloads a zip or DLL to a file (written to .part first, then moved).</summary>
        public static void Download(string url, string destFile, string[] extraHosts = null)
        {
            if (!IsDownloadable(destFile)) throw new InvalidOperationException("Only .zip and .dll files are downloaded");
            Directory.CreateDirectory(Path.GetDirectoryName(destFile));
            var part = destFile + ".part";
            Exception last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(1500 * attempt * attempt);
                try
                {
                    using (var resp = Send(url, null, null, HttpCompletionOption.ResponseHeadersRead, null, extraHosts))
                    {
                        if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500) { last = new HttpRequestException($"{(int)resp.StatusCode} from {Safe(url)}"); continue; }
                        if (!resp.IsSuccessStatusCode) throw new IOException($"{(int)resp.StatusCode} {resp.ReasonPhrase} downloading {Safe(url)}");
                        using (var s = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        using (var f = File.Create(part)) s.CopyTo(f);
                    }
                    if (File.Exists(destFile)) File.Delete(destFile);
                    File.Move(part, destFile);
                    return;
                }
                catch (HttpRequestException e) { last = e; }
                catch (System.Threading.Tasks.TaskCanceledException e) { last = new TimeoutException("Timed out: " + Safe(url), e); }
            }
            try { File.Delete(part); } catch (IOException) { }
            throw new IOException($"Could not download {Safe(url)}: {last?.Message}", last);
        }
    }
}
