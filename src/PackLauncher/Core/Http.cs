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

    /// <summary>All network access. Package downloads are limited to Thunderstore and GitHub hosts.</summary>
    public static class Http
    {
        static readonly HttpClient Client;

        static Http()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var handler = new HttpClientHandler { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
            Client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
            Client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        }

        static readonly string[] DownloadHosts = { "thunderstore.io", "github.com", "api.github.com", "raw.githubusercontent.com" };

        /// <summary>Only Thunderstore and GitHub, over https (redirects from there to their CDNs are followed).</summary>
        public static void CheckDownloadHost(string url)
        {
            var u = new Uri(url);
            if (u.Scheme != Uri.UriSchemeHttps || !DownloadHosts.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Refusing to download from {u.Host}: packages only come from thunderstore.io and github.com.");
        }

        /// <summary>GET with retries for 429/5xx and network errors. Throws on other failures.</summary>
        public static HttpResult Get(string url, string accept = null, string etag = null, bool gitHubApi = false)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(1500 * attempt * attempt);
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        if (accept != null) req.Headers.Accept.ParseAdd(accept);
                        if (etag != null) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
                        using (var resp = Client.SendAsync(req).GetAwaiter().GetResult())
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
                            if (!resp.IsSuccessStatusCode)
                                return new HttpResult { Status = resp.StatusCode, Body = body };
                            return new HttpResult { Status = resp.StatusCode, Body = body, ETag = resp.Headers.ETag?.ToString() };
                        }
                    }
                }
                catch (GitHubRateLimitException) { throw; }
                catch (HttpRequestException e) { last = e; }
                catch (System.Threading.Tasks.TaskCanceledException e) { last = new TimeoutException("Timed out: " + url, e); }
            }
            throw new IOException($"Could not reach {url}: {last?.Message}", last);
        }

        public static string GetText(string url)
        {
            var r = Get(url);
            if (r.Status != HttpStatusCode.OK) throw new IOException($"{(int)r.Status} {r.Status} from {url}");
            return r.Body;
        }

        /// <summary>Downloads to a file (written to .part first, then moved). Only Thunderstore/GitHub hosts.</summary>
        public static void Download(string url, string destFile)
        {
            CheckDownloadHost(url);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile));
            var part = destFile + ".part";
            Exception last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (attempt > 0) Thread.Sleep(1500 * attempt * attempt);
                try
                {
                    using (var resp = Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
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
