using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;

namespace PackLauncher.Core
{
    /// <summary>One version of one package, wherever it comes from.</summary>
    public sealed class VersionInfo
    {
        public string Namespace { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Description { get; set; }
        public string WebsiteUrl { get; set; }
        public string DownloadUrl { get; set; }
        public List<string> Dependencies { get; set; } = new List<string>();
        public string Key => Namespace + "-" + Name;
        public string FullName => Key + "-" + Version;
    }

    public sealed class ProfileCodeMod
    {
        public string Key;
        public string Version;
        public bool Enabled;
    }

    public static class Thunderstore
    {
        const string Api = "https://thunderstore.io/api/experimental";
        static string MetaDir => Path.Combine(AppInfo.CacheDir, "thunderstore-meta");
        static string PackagesDir => Path.Combine(AppInfo.CacheDir, "packages");
        static string CodesDir => Path.Combine(AppInfo.CacheDir, "profile-codes");

        static VersionInfo FromJson(IDictionary<string, object> v)
        {
            var info = new VersionInfo
            {
                Namespace = Json.Str(v, "namespace"),
                Name = Json.Str(v, "name"),
                Version = Json.Str(v, "version_number"),
                Description = Json.Str(v, "description"),
                WebsiteUrl = Json.Str(v, "website_url"),
                DownloadUrl = Json.Str(v, "download_url"),
            };
            if (v.TryGetValue("dependencies", out var deps) && Json.AsList(deps) is System.Collections.IList l)
                foreach (var d in l) if (d is string s) info.Dependencies.Add(s);
            if (info.Namespace == null || info.Name == null || info.Version == null) throw new InvalidDataException("Thunderstore sent an incomplete package description");
            return info;
        }

        /// <summary>A specific version. Versions never change on Thunderstore, so the answer is cached for good.</summary>
        public static VersionInfo GetVersion(string ns, string name, string version)
        {
            var cache = Path.Combine(MetaDir, $"{ns}-{name}-{version}.json");
            if (File.Exists(cache))
            {
                try { return FromJson(Json.AsObject(Json.Parse(File.ReadAllText(cache)))); }
                catch (Exception) { File.Delete(cache); }
            }
            var url = $"{Api}/package/{Uri.EscapeDataString(ns)}/{Uri.EscapeDataString(name)}/{Uri.EscapeDataString(version)}/";
            var r = Http.Get(url);
            if (r.Status == HttpStatusCode.NotFound) throw new InvalidDataException($"{ns}-{name}-{version} is not on Thunderstore (removed, or a typo?)");
            if (r.Status != HttpStatusCode.OK) throw new IOException($"Thunderstore answered {(int)r.Status} for {ns}-{name}-{version}");
            var info = FromJson(Json.AsObject(Json.Parse(r.Body)));
            Directory.CreateDirectory(MetaDir);
            File.WriteAllText(cache, r.Body);
            return info;
        }

        /// <summary>The newest version (asked every time).</summary>
        public static VersionInfo GetLatest(string ns, string name)
        {
            var url = $"{Api}/package/{Uri.EscapeDataString(ns)}/{Uri.EscapeDataString(name)}/";
            var r = Http.Get(url);
            if (r.Status == HttpStatusCode.NotFound) throw new InvalidDataException($"{ns}-{name} is not on Thunderstore (removed, or a typo?)");
            if (r.Status != HttpStatusCode.OK) throw new IOException($"Thunderstore answered {(int)r.Status} for {ns}-{name}");
            var obj = Json.AsObject(Json.Parse(r.Body));
            var latest = obj != null && obj.TryGetValue("latest", out var l) ? Json.AsObject(l) : null;
            if (latest == null) throw new InvalidDataException($"Thunderstore sent no latest version for {ns}-{name}");
            var info = FromJson(latest);
            Directory.CreateDirectory(MetaDir);
            File.WriteAllText(Path.Combine(MetaDir, info.FullName + ".json"), Json.Serialize(latest));
            return info;
        }

        /// <summary>The package zip, downloaded once into the cache (keyed by package and version).</summary>
        public static string PackageZip(VersionInfo v)
        {
            var path = Path.Combine(PackagesDir, v.FullName + ".zip");
            if (File.Exists(path) && IsZip(path)) return path;
            var url = v.DownloadUrl ?? $"https://thunderstore.io/package/download/{v.Namespace}/{v.Name}/{v.Version}/";
            Http.Download(url, path);
            if (!IsZip(path)) { File.Delete(path); throw new InvalidDataException($"The download of {v.FullName} is not a valid zip"); }
            return path;
        }

        public static bool IsZip(string path)
        {
            try { using (var z = ZipFile.OpenRead(path)) return z.Entries.Count >= 0; }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
        }

        /// <summary>
        /// Downloads an r2modman profile code (never uploads): the body is "#r2modman\n" + base64 of a zip
        /// holding export.r2x and config files. A code's contents never change, so it is cached.
        /// </summary>
        public static string ProfileCodeZip(string code)
        {
            var path = Path.Combine(CodesDir, PackLocation.Sanitize(code) + ".zip");
            if (File.Exists(path) && IsZip(path)) return path;
            var url = $"{Api}/legacyprofile/get/{Uri.EscapeDataString(code)}/";
            var r = Http.Get(url);
            if (r.Status == HttpStatusCode.NotFound) throw new InvalidDataException($"Thunderstore doesn't know profile code {code} (codes expire after a while; ask for a new one)");
            if (r.Status != HttpStatusCode.OK) throw new IOException($"Thunderstore answered {(int)r.Status} for profile code {code}");
            var bytes = DecodeProfileCode(r.Body);
            Directory.CreateDirectory(CodesDir);
            File.WriteAllBytes(path, bytes);
            if (!IsZip(path)) { File.Delete(path); throw new InvalidDataException($"Profile code {code} did not contain a valid zip"); }
            return path;
        }

        public static byte[] DecodeProfileCode(string body)
        {
            const string header = "#r2modman";
            var t = body.TrimStart('﻿');
            if (!t.StartsWith(header)) throw new InvalidDataException("This is not an r2modman profile (no #r2modman header)");
            var b64 = t.Substring(header.Length).Trim();
            try { return Convert.FromBase64String(b64); }
            catch (FormatException) { throw new InvalidDataException("The profile code's data is not valid base64"); }
        }

        /// <summary>Reads export.r2x (YAML) from a profile code zip.</summary>
        public static List<ProfileCodeMod> ReadExport(string zipPath, out string profileName)
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals("export.r2x", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("The profile has no export.r2x");
                using (var s = new StreamReader(entry.Open(), Encoding.UTF8))
                    return ParseExport(s.ReadToEnd(), out profileName);
            }
        }

        public static List<ProfileCodeMod> ParseExport(string yaml, out string profileName)
        {
            var root = MiniYaml.Parse(yaml) as Dictionary<string, object> ?? throw new InvalidDataException("export.r2x is not a YAML map");
            profileName = root.TryGetValue("profileName", out var pn) ? pn as string : null;
            var result = new List<ProfileCodeMod>();
            if (!root.TryGetValue("mods", out var mods) || mods == null) return result;
            if (!(mods is List<object> list)) throw new InvalidDataException("export.r2x: \"mods\" is not a list");
            foreach (var m in list)
            {
                var mm = m as Dictionary<string, object> ?? throw new InvalidDataException("export.r2x: a mod entry is not a map");
                var name = mm.TryGetValue("name", out var n) ? n as string : null;
                if (!PackageId.TryParse(name, out var id, out var err) || id.Version != null) throw new InvalidDataException("export.r2x: " + err);
                var ver = mm.TryGetValue("version", out var vo) ? vo as Dictionary<string, object> : null;
                string Part(string k) => ver != null && ver.TryGetValue(k, out var x) && x is string xs && int.TryParse(xs, out _) ? xs : throw new InvalidDataException($"export.r2x: {name} has no version.{k}");
                bool enabled = !mm.TryGetValue("enabled", out var en) || !(en is string es) || !es.Equals("false", StringComparison.OrdinalIgnoreCase);
                result.Add(new ProfileCodeMod { Key = id.Key, Version = $"{Part("major")}.{Part("minor")}.{Part("patch")}", Enabled = enabled });
            }
            return result;
        }
    }

    public sealed class GitHubRelease
    {
        public string Tag;
        public string AssetName;
        public string AssetUrl;
        public string HtmlUrl;
    }

    public static class GitHub
    {
        static string Dir => Path.Combine(AppInfo.CacheDir, "github");

        sealed class Cached { public string ETag { get; set; } public string Body { get; set; } public DateTime CheckedUtc { get; set; } }

        /// <summary>
        /// The latest (or pinned) release. Answers are cached: reused for 10 minutes (pinned tags: 12 hours),
        /// then re-checked with If-None-Match. If GitHub's 60-an-hour limit is hit, a cached answer is used if there is one.
        /// </summary>
        public static GitHubRelease GetRelease(GitHubRepo repo, Log log)
        {
            var cacheFile = Path.Combine(Dir, PackLocation.Sanitize($"{repo.Owner}_{repo.Repo}_{repo.Tag ?? "latest"}") + ".json");
            Cached cached = null;
            if (File.Exists(cacheFile)) { try { cached = Json.Deserialize<Cached>(File.ReadAllText(cacheFile)); } catch (Exception) { cached = null; } }
            var fresh = repo.Tag == null ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(12);
            string body = null;
            if (cached?.Body != null && DateTime.UtcNow - cached.CheckedUtc < fresh) body = cached.Body;
            else
            {
                var url = repo.Tag == null
                    ? $"https://api.github.com/repos/{repo.Owner}/{repo.Repo}/releases/latest"
                    : $"https://api.github.com/repos/{repo.Owner}/{repo.Repo}/releases/tags/{Uri.EscapeDataString(repo.Tag)}";
                try
                {
                    var r = Http.Get(url, "application/vnd.github+json", cached?.Body != null ? cached.ETag : null, gitHubApi: true);
                    if (r.Status == HttpStatusCode.NotFound && repo.Tag == null)
                    {
                        // GitHub's "latest" skips pre-releases. A repo with only pre-releases: use the newest of those.
                        r = Http.Get($"https://api.github.com/repos/{repo.Owner}/{repo.Repo}/releases?per_page=20", "application/vnd.github+json", null, gitHubApi: true);
                        if (r.Status == HttpStatusCode.OK) r.ETag = null; // the list's ETag doesn't fit the "latest" address next time
                    }
                    if (r.Status == HttpStatusCode.NotModified) body = cached.Body;
                    else if (r.Status == HttpStatusCode.NotFound)
                        throw new InvalidDataException(repo.Tag == null ? $"GitHub: {repo.Slug} has no releases (or the repo is private or doesn't exist)" : $"GitHub: {repo.Slug} has no release tagged {repo.Tag}");
                    else if (r.Status != HttpStatusCode.OK) throw new IOException($"GitHub answered {(int)r.Status} for {repo.Slug}");
                    else body = r.Body;
                    Directory.CreateDirectory(Dir);
                    File.WriteAllText(cacheFile, Json.Serialize(new Cached { ETag = r.ETag ?? cached?.ETag, Body = body, CheckedUtc = DateTime.UtcNow }));
                }
                catch (GitHubRateLimitException e)
                {
                    if (cached?.Body == null) throw;
                    log.Warn($"{e.Message} Using the release of {repo.Slug} found at {cached.CheckedUtc.ToLocalTime():yyyy-MM-dd HH:mm}.");
                    body = cached.Body;
                }
            }
            return ParseRelease(repo, body, log);
        }

        /// <summary>
        /// One release (from /releases/latest or /releases/tags/x), or a list of releases (from /releases, newest first:
        /// the newest that isn't a draft is used). Picks the release's .zip.
        /// </summary>
        public static GitHubRelease ParseRelease(GitHubRepo repo, string body, Log log)
        {
            var parsed = Json.Parse(body);
            var rel = Json.AsObject(parsed);
            if (rel == null && Json.AsList(parsed) is System.Collections.IList list)
            {
                rel = list.Cast<object>().Select(Json.AsObject).FirstOrDefault(x => x != null && !(x.TryGetValue("draft", out var d) && d is bool b && b))
                    ?? throw new InvalidDataException($"GitHub: {repo.Slug} has no releases (or the repo is private or doesn't exist)");
                log.Info($"{repo.Slug} has only pre-releases; using the newest, {Json.Str(rel, "tag_name")}");
            }
            if (rel == null) throw new InvalidDataException($"GitHub sent something unexpected for {repo.Slug}");
            var assets = (Json.AsList(rel.TryGetValue("assets", out var a) ? a : null) ?? new object[0]).Cast<object>().Select(Json.AsObject).Where(x => x != null).ToList();
            var zips = assets.Where(x => (Json.Str(x, "name") ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
            var tag = Json.Str(rel, "tag_name");
            if (zips.Count == 0) throw new InvalidDataException($"GitHub: release {tag} of {repo.Slug} has no .zip file attached");
            if (zips.Count > 1) log.Warn($"{repo.Slug} {tag} has {zips.Count} zip files; using {Json.Str(zips[0], "name")}");
            return new GitHubRelease { Tag = tag, AssetName = Json.Str(zips[0], "name"), AssetUrl = Json.Str(zips[0], "browser_download_url"), HtmlUrl = Json.Str(rel, "html_url") };
        }

        /// <summary>The release's zip, cached by repo, tag and file name.</summary>
        public static string AssetZip(GitHubRepo repo, GitHubRelease rel)
        {
            var path = Path.Combine(Dir, "assets", PackLocation.Sanitize(repo.Owner + "_" + repo.Repo), PackLocation.Sanitize(rel.Tag), PackLocation.Sanitize(rel.AssetName));
            if (File.Exists(path) && Thunderstore.IsZip(path)) return path;
            Http.Download(rel.AssetUrl, path);
            if (!Thunderstore.IsZip(path)) { File.Delete(path); throw new InvalidDataException($"{rel.AssetName} from {repo.Slug} is not a valid zip"); }
            return path;
        }

        /// <summary>Reads manifest.json (Thunderstore format) from a release zip. The namespace is the repo owner ('-' becomes '_').</summary>
        public static VersionInfo ReadManifest(GitHubRepo repo, string zipPath)
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                ZipSafety.CheckAll(zip);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"{repo.Slug}: the release zip has no manifest.json at its root (it must be a Thunderstore-format zip)");
                string text;
                using (var s = new StreamReader(entry.Open(), Encoding.UTF8)) text = s.ReadToEnd();
                var m = Json.AsObject(Json.Parse(text.TrimStart('﻿'))) ?? throw new InvalidDataException($"{repo.Slug}: manifest.json is not an object");
                var name = Json.Str(m, "name");
                var ver = Json.Str(m, "version_number");
                if (!PackageId.TryParse("x-" + name, out _, out _)) throw new InvalidDataException($"{repo.Slug}: manifest.json has a bad name \"{name}\"");
                if (!PackageId.TryParse("x-y-" + ver, out _, out _)) throw new InvalidDataException($"{repo.Slug}: manifest.json has a bad version_number \"{ver}\"");
                var info = new VersionInfo
                {
                    Namespace = NamespaceFor(repo.Owner), Name = name, Version = ver,
                    Description = Json.Str(m, "description"), WebsiteUrl = Json.Str(m, "website_url") ?? $"https://github.com/{repo.Slug}",
                };
                if (m.TryGetValue("dependencies", out var deps) && Json.AsList(deps) is System.Collections.IList l)
                    foreach (var d in l) if (d is string s) info.Dependencies.Add(s);
                return info;
            }
        }

        public static string NamespaceFor(string owner)
        {
            var sb = new StringBuilder();
            foreach (var c in owner) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return sb.ToString();
        }
    }
}
