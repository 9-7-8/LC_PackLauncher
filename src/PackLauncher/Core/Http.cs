using System;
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

        public static bool IsAllowed(Uri u) =>
            u.Scheme == Uri.UriSchemeHttps && AllowedHosts.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase));

        public static void CheckHost(Uri u)
        {
            if (!IsAllowed(u))
                throw new InvalidOperationException($"Refusing to connect to {u.Scheme}://{u.Host}: {AppInfo.Name} only uses https to Thunderstore and GitHub.");
        }

        /// <summary>Sends a GET, following up to 5 redirects, each checked against AllowedHosts. Caller disposes.</summary>
        static HttpResponseMessage Send(string url, string accept, string etag, HttpCompletionOption option)
        {
            var uri = new Uri(url);
            for (int hop = 0; hop < 6; hop++)
            {
                CheckHost(uri);
                var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (accept != null) req.Headers.Accept.ParseAdd(accept);
                if (etag != null && hop == 0) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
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
        public static HttpResult Get(string url, string accept = null, string etag = null, bool gitHubApi = false)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(1500 * attempt * attempt);
                try
                {
                    using (var resp = Send(url, accept, etag, HttpCompletionOption.ResponseContentRead))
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
                        { last = new HttpRequestException($"{(int)resp.StatusCode} {resp.ReasonPhrase} from {url}"); continue; }
                        var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                        return new HttpResult { Status = resp.StatusCode, Body = body, ETag = resp.IsSuccessStatusCode ? resp.Headers.ETag?.ToString() : null };
                    }
                }
                catch (HttpRequestException e) { last = e; }
                catch (System.Threading.Tasks.TaskCanceledException e) { last = new TimeoutException("Timed out: " + url, e); }
            }
            throw new IOException($"Could not reach {url}: {last?.Message}", last);
        }

        /// <summary>Downloads a zip to a file (written to .part first, then moved).</summary>
        public static void Download(string url, string destFile)
        {
            if (!destFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Only .zip files are downloaded");
            Directory.CreateDirectory(Path.GetDirectoryName(destFile));
            var part = destFile + ".part";
            Exception last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(1500 * attempt * attempt);
                try
                {
                    using (var resp = Send(url, null, null, HttpCompletionOption.ResponseHeadersRead))
                    {
                        if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500) { last = new HttpRequestException($"{(int)resp.StatusCode} from {url}"); continue; }
                        if (!resp.IsSuccessStatusCode) throw new IOException($"{(int)resp.StatusCode} {resp.ReasonPhrase} downloading {url}");
                        using (var s = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        using (var f = File.Create(part)) s.CopyTo(f);
                    }
                    if (File.Exists(destFile)) File.Delete(destFile);
                    File.Move(part, destFile);
                    return;
                }
                catch (HttpRequestException e) { last = e; }
                catch (System.Threading.Tasks.TaskCanceledException e) { last = new TimeoutException("Timed out: " + url, e); }
            }
            try { File.Delete(part); } catch (IOException) { }
            throw new IOException($"Could not download {url}: {last?.Message}", last);
        }
    }
}
