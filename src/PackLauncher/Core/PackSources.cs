using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace PackLauncher.Core
{
    /// <summary>
    /// One kind of place mods come from. To add a new kind: write a class implementing ISource and register
    /// its "type" name and parser in PackParser.Types. Nothing else needs to change.
    /// </summary>
    public interface ISource
    {
        string Type { get; }
        /// <summary>True for sources a Thunderstore mod manager installs itself (skipped in Lite mode).</summary>
        bool ThunderstoreOnly { get; }
        /// <summary>One line per thing this source downloads from, for the confirmation before the first install.</summary>
        IEnumerable<string> Describe();
        /// <summary>Works out exact versions and adds them with ctx.Put. May download (into the cache) to read manifests.</summary>
        void Resolve(ResolveContext ctx);
    }

    public sealed class Pack
    {
        public string Name;
        public string Description;
        public List<ISource> Sources = new List<ISource>();
        /// <summary>
        /// "replaces": original Author-Mod -> the pack's own replacement (a fork with the same plugin GUID).
        /// A dependency on the original is satisfied by the replacement, so the original isn't installed next to it.
        /// </summary>
        public Dictionary<string, string> Replaces = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public List<string> DescribeSources() => Sources.SelectMany(s => s.Describe())
            .Concat(Replaces.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"Replaces {kv.Key} with {kv.Value} (mods that need {kv.Key} get {kv.Value})")).ToList();

        /// <summary>Changes whenever the set of places the pack downloads from changes (used to ask again).</summary>
        public string SourcesFingerprint() => string.Join("\n", DescribeSources());
    }

    public static class PackParser
    {
        /// <summary>Every source type this version understands, by its "type" name.</summary>
        public static readonly Dictionary<string, Func<IDictionary<string, object>, int, ISource>> Types =
            new Dictionary<string, Func<IDictionary<string, object>, int, ISource>>
            {
                ["thunderstore-code"] = ThunderstoreCodeSource.Parse,
                ["thunderstore"] = ThunderstoreSource.Parse,
                ["github"] = GitHubSource.Parse,
                ["url"] = UrlSource.Parse,
                ["nexus"] = NexusSource.Parse,
            };

        public static Pack Parse(string json)
        {
            object root;
            try { root = Json.Parse(json); }
            catch (Exception e) { throw new FormatException("The pack file is not valid JSON: " + e.Message); }
            var obj = Json.AsObject(root) ?? throw new FormatException("The pack file must be a JSON object with a \"sources\" list.");
            var pack = new Pack { Name = Json.Str(obj, "name"), Description = Json.Str(obj, "description") };
            if (!obj.TryGetValue("sources", out var srcObj) || !(Json.AsList(srcObj) is System.Collections.IList sources) || sources.Count == 0)
                throw new FormatException("The pack file needs a non-empty \"sources\" list.");
            int n = 0;
            foreach (var s in sources)
            {
                n++;
                var so = Json.AsObject(s) ?? throw new FormatException($"Source {n} is not an object.");
                var type = Json.Str(so, "type");
                if (type == null) throw new FormatException($"Source {n} has no \"type\".");
                if (!Types.TryGetValue(type, out var parse))
                    throw new FormatException($"Source {n} has type \"{type}\", which this version of {AppInfo.Name} ({AppInfo.Version}) doesn't know. A newer version may.");
                pack.Sources.Add(parse(so, n));
            }
            if (obj.TryGetValue("replaces", out var rep))
            {
                var ro = Json.AsObject(rep) ?? throw new FormatException("\"replaces\" must be an object: { \"Original-Mod\": \"Fork-Mod\" }.");
                foreach (var kv in ro)
                {
                    if (!PackageId.TryParse(kv.Key, out var from, out _) || from.Version != null || !(kv.Value is string to) || !PackageId.TryParse(to, out var toId, out _) || toId.Version != null)
                        throw new FormatException($"\"replaces\": \"{kv.Key}\" -> \"{kv.Value}\" must both be Author-Mod, without a version.");
                    if (from.Key.Equals(toId.Key, StringComparison.OrdinalIgnoreCase)) throw new FormatException($"\"replaces\": {from.Key} can't replace itself.");
                    pack.Replaces[from.Key] = toId.Key;
                }
            }
            return pack;
        }

        // ---- helpers for source parsers ----

        public static List<object> List(IDictionary<string, object> so, string key, int n)
        {
            if (!so.TryGetValue(key, out var v) || !(Json.AsList(v) is System.Collections.IList l) || l.Count == 0)
                throw new FormatException($"Source {n} needs a non-empty \"{key}\" list.");
            return l.Cast<object>().ToList();
        }

        public static List<string> Strings(IDictionary<string, object> so, string key, int n) =>
            List(so, key, n).Select(x => x is string str ? str.Trim() : throw new FormatException($"Source {n}: every entry in \"{key}\" must be a string.")).ToList();

        public static List<IDictionary<string, object>> Objects(IDictionary<string, object> so, string key, int n) =>
            List(so, key, n).Select(x => Json.AsObject(x) ?? throw new FormatException($"Source {n}: every entry in \"{key}\" must be an object.")).ToList();

        public static int? Int(IDictionary<string, object> o, string key, int n, bool required)
        {
            if (!o.TryGetValue(key, out var v) || v == null)
            {
                if (required) throw new FormatException($"Source {n}: \"{key}\" is missing.");
                return null;
            }
            if (v is int i && i > 0) return i;
            if (v is long l && l > 0 && l <= int.MaxValue) return (int)l;
            if (v is string s && int.TryParse(s, out var p) && p > 0) return p;
            throw new FormatException($"Source {n}: \"{key}\" must be a positive number.");
        }
    }

    /// <summary>What a source sees while resolving.</summary>
    public sealed class ResolveContext
    {
        public Log Log;
        public Resolution Res;
        public bool Lite;
        public int Index;
        Func<NexusClient> nexusFactory;
        NexusClient nexus;

        public ResolveContext(Log log, Resolution res, bool lite, Func<NexusClient> nexusFactory)
        { Log = log; Res = res; Lite = lite; this.nexusFactory = nexusFactory; }

        /// <summary>The Nexus client (asks for the key the first time a Nexus source needs it).</summary>
        public NexusClient Nexus => nexus ?? (nexus = nexusFactory());

        public void Put(WantedPackage p)
        {
            if (Res.Packages.TryGetValue(p.Key, out var old) && (old.Version != p.Version || old.Identity != p.Identity))
                Log.Info($"  {p.Key}: {p.Version} from {p.Source} replaces {old.Version} from {old.Source}");
            Res.Packages[p.Key] = p;
            if (Index >= 1 && Index <= Res.BySource.Count) Res.BySource[Index - 1]?.Add(p);
        }
    }

    // ---- Thunderstore ----------------------------------------------------------------------------

    public sealed class ThunderstoreCodeSource : ISource
    {
        public string Type => "thunderstore-code";
        public bool ThunderstoreOnly => true;
        public string Code;
        static readonly Regex CodePattern = new Regex(@"^[A-Za-z0-9-]{8,64}$");

        public static ISource Parse(IDictionary<string, object> so, int n)
        {
            var code = (Json.Str(so, "code") ?? "").Trim();
            if (!CodePattern.IsMatch(code)) throw new FormatException($"Source {n}: \"code\" must be a Thunderstore profile code.");
            return new ThunderstoreCodeSource { Code = code };
        }

        public IEnumerable<string> Describe() { yield return $"Thunderstore profile code {Code} (its mods and settings, from thunderstore.io)"; }

        public void Resolve(ResolveContext ctx)
        {
            ctx.Log.Info($"Source {ctx.Index}: Thunderstore profile code {Code}");
            var zip = Thunderstore.ProfileCodeZip(Code);
            var mods = Thunderstore.ReadExport(zip, out var profileName);
            ctx.Log.Info($"  profile \"{profileName}\": {mods.Count} mods");
            foreach (var d in mods.Where(m => !m.Enabled)) ctx.Log.Info($"  {d.Key} is turned off in that profile: not installed");
            var infos = Resolver.FetchVersions(mods.Where(m => m.Enabled).Select(m => (m.Key, m.Version)).ToList());
            foreach (var i in infos) ctx.Put(WantedPackage.FromThunderstore(i, "code " + Code, true));
            ctx.Res.ProfileCodes.Add((Code, zip));
        }
    }

    public sealed class ThunderstoreSource : ISource
    {
        public string Type => "thunderstore";
        public bool ThunderstoreOnly => true;
        public List<PackageId> Mods = new List<PackageId>();

        public static ISource Parse(IDictionary<string, object> so, int n)
        {
            var ts = new ThunderstoreSource();
            foreach (var m in PackParser.Strings(so, "mods", n)) ts.Mods.Add(PackageId.TryParse(m, out var id, out var err) ? id : throw new FormatException($"Source {n}: {err}"));
            return ts;
        }

        public IEnumerable<string> Describe() => Mods.Select(m => $"Thunderstore: {m} " + (m.Version == null ? "(latest)" : "") + $"  https://thunderstore.io/c/lethal-company/p/{m.Namespace}/{m.Name}/");

        public void Resolve(ResolveContext ctx)
        {
            ctx.Log.Info($"Source {ctx.Index}: {Mods.Count} Thunderstore mods");
            var infos = new VersionInfo[Mods.Count];
            Resolver.RunParallel(Enumerable.Range(0, Mods.Count), i =>
            {
                var m = Mods[i];
                infos[i] = m.Version == null ? Thunderstore.GetLatest(m.Namespace, m.Name) : Thunderstore.GetVersion(m.Namespace, m.Name, m.Version);
            });
            foreach (var i in infos) ctx.Put(WantedPackage.FromThunderstore(i, "thunderstore", true));
        }
    }

    // ---- GitHub releases -------------------------------------------------------------------------

    public sealed class GitHubRepo
    {
        public string Owner, Repo, Tag; // Tag null = latest release
        public string Slug => Owner + "/" + Repo;
        public override string ToString() => Tag == null ? Slug : Slug + "@" + Tag;
    }

    public sealed class GitHubSource : ISource
    {
        public string Type => "github";
        public bool ThunderstoreOnly => false;
        public List<GitHubRepo> Repos = new List<GitHubRepo>();
        static readonly Regex GhPart = new Regex(@"^[A-Za-z0-9_.-]+$");

        public static ISource Parse(IDictionary<string, object> so, int n)
        {
            var gs = new GitHubSource();
            foreach (var r in PackParser.Strings(so, "repos", n)) gs.Repos.Add(ParseRepo(r, n));
            return gs;
        }

        public static GitHubRepo ParseRepo(string text, int n = 0)
        {
            var t = text.Trim();
            string tag = null;
            int at = t.IndexOf('@');
            if (at >= 0) { tag = t.Substring(at + 1); t = t.Substring(0, at); if (tag.Length == 0 || tag.Contains("/") || tag.Contains("..")) throw new FormatException($"Source {n}: bad release tag in \"{text}\"."); }
            var parts = t.Split('/');
            if (parts.Length != 2 || !GhPart.IsMatch(parts[0]) || !GhPart.IsMatch(parts[1]) || parts.Any(p => p.Trim('.').Length == 0))
                throw new FormatException($"Source {n}: \"{text}\" is not a GitHub repo (expected owner/repo or owner/repo@tag).");
            return new GitHubRepo { Owner = parts[0], Repo = parts[1], Tag = tag };
        }

        public IEnumerable<string> Describe() => Repos.Select(r => $"GitHub release: {r} " + (r.Tag == null ? "(latest)" : "") + $"  https://github.com/{r.Slug}/releases");

        public void Resolve(ResolveContext ctx)
        {
            ctx.Log.Info($"Source {ctx.Index}: {Repos.Count} GitHub releases");
            foreach (var repo in Repos)
            {
                var rel = GitHub.GetRelease(repo, ctx.Log);
                var zip = GitHub.AssetZip(repo, rel);
                var info = GitHub.ReadManifest(repo, zip);
                info.DownloadUrl = rel.AssetUrl;
                ctx.Log.Info($"  {repo.Slug}: release {rel.Tag}, {rel.AssetName} -> {info.FullName}");
                ctx.Put(new WantedPackage
                {
                    Info = info, Source = "github " + repo.Slug, Identity = $"github:{repo.Slug}@{rel.Tag}/{rel.AssetName}",
                    Explicit = true, Fetch = () => zip, TrustedLayout = true,
                });
            }
        }
    }

    // ---- direct links --------------------------------------------------------------------------

    public sealed class UrlMod
    {
        public string Url, Version, Sha256, FileName;
        public PackageId Id;
    }

    /// <summary>
    /// Direct https links to a Thunderstore-format zip, a plain BepInEx plugin zip, or a single .dll.
    /// Each needs a name (Author-Mod) and version; "sha256" is optional and refused on mismatch.
    /// </summary>
    public sealed class UrlSource : ISource
    {
        public string Type => "url";
        public bool ThunderstoreOnly => false;
        public List<UrlMod> Mods = new List<UrlMod>();
        static readonly Regex VersionPattern = new Regex(@"^[0-9A-Za-z.+_-]{1,40}$");
        static readonly Regex Sha = new Regex("^[0-9a-fA-F]{64}$");

        public static ISource Parse(IDictionary<string, object> so, int n)
        {
            var us = new UrlSource();
            foreach (var m in PackParser.Objects(so, "mods", n))
            {
                var url = (Json.Str(m, "url") ?? "").Trim();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort)
                    throw new FormatException($"Source {n}: \"{url}\" is not an https link.");
                var file = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                if (!Http.IsDownloadable(file)) throw new FormatException($"Source {n}: {url} must end in .zip or .dll.");
                if (!PackageId.TryParse(Json.Str(m, "name"), out var id, out var err) || id.Version != null)
                    throw new FormatException($"Source {n}: each url mod needs a \"name\" like Author-Mod. " + (err ?? ""));
                var ver = (Json.Str(m, "version") ?? "").Trim();
                if (!VersionPattern.IsMatch(ver)) throw new FormatException($"Source {n}: {id.Key} needs a \"version\" like 1.0.0.");
                var sha = Json.Str(m, "sha256")?.Trim();
                if (sha != null && !Sha.IsMatch(sha)) throw new FormatException($"Source {n}: {id.Key} has a bad \"sha256\" (64 hex digits).");
                us.Mods.Add(new UrlMod { Url = url, Id = id, Version = ver, Sha256 = sha?.ToLowerInvariant(), FileName = ZipSafety.SafeFileName(file) });
            }
            return us;
        }

        public IEnumerable<string> Describe() => Mods.Select(m => $"Direct link: {m.Id.Key} {m.Version}  {m.Url}" + (m.Sha256 != null ? "  (checked against its SHA-256)" : ""));

        public void Resolve(ResolveContext ctx)
        {
            ctx.Log.Info($"Source {ctx.Index}: {Mods.Count} direct links");
            foreach (var m in Mods)
            {
                var path = Path.Combine(AppInfo.CacheDir, "url", Hashing.Short(m.Url + "\n" + m.Version + "\n" + m.Sha256), m.FileName);
                var host = new[] { new Uri(m.Url).Host };
                if (!File.Exists(path) || (m.Sha256 != null && Hashing.Sha256File(path) != m.Sha256)) Http.Download(m.Url, path, host);
                if (m.Sha256 != null)
                {
                    var got = Hashing.Sha256File(path);
                    if (got != m.Sha256) { File.Delete(path); throw new InvalidDataException($"{m.Id.Key}: the download's SHA-256 is {got}, but the pack says {m.Sha256}. Refusing to install it."); }
                }
                var info = new VersionInfo { Namespace = m.Id.Namespace, Name = m.Id.Name, Version = m.Version, DownloadUrl = m.Url, WebsiteUrl = m.Url };
                Manifest.AddDependencies(path, info);
                ctx.Log.Info($"  {m.Id.Key} {m.Version} from {Http.Safe(m.Url)}");
                ctx.Put(new WantedPackage { Info = info, Source = "url " + new Uri(m.Url).Host, Identity = $"url:{m.Url}#{m.Sha256}", Explicit = true, Fetch = () => path });
            }
        }
    }

    // ---- Nexus Mods -----------------------------------------------------------------------------

    public sealed class NexusMod { public int Id; public int? File; }

    /// <summary>
    /// Mods from nexusmods.com/lethalcompany through the official API (needs the user's own API key).
    /// Premium members download directly; everyone else clicks "Mod Manager Download" on the mod's page,
    /// which hands this app an nxm:// link (see NexusDownloadForm).
    /// </summary>
    public sealed class NexusSource : ISource
    {
        public string Type => "nexus";
        public bool ThunderstoreOnly => false;
        public List<NexusMod> Mods = new List<NexusMod>();

        public static ISource Parse(IDictionary<string, object> so, int n)
        {
            var ns = new NexusSource();
            foreach (var m in PackParser.Objects(so, "mods", n))
                ns.Mods.Add(new NexusMod { Id = PackParser.Int(m, "id", n, true).Value, File = PackParser.Int(m, "file", n, false) });
            return ns;
        }

        public IEnumerable<string> Describe() => Mods.Select(m => $"Nexus Mods: mod {m.Id}" + (m.File == null ? " (latest main file)" : $" file {m.File}") + $"  {NexusClient.ModPage(m.Id)}");

        public void Resolve(ResolveContext ctx)
        {
            ctx.Log.Info($"Source {ctx.Index}: {Mods.Count} Nexus Mods mods");
            var client = ctx.Nexus;
            foreach (var m in Mods)
            {
                var file = client.PickFile(m.Id, m.File);
                var modName = client.ModName(m.Id);
                if (!Http.IsDownloadable(file.FileName))
                    throw new InvalidDataException($"Nexus mod {m.Id} ({modName}): its file \"{file.FileName}\" is not a .zip or .dll. {AppInfo.Name} can't unpack other archive types (7z, rar); ask the pack's author to pick another mod or a zip file.");
                var path = NexusClient.CachePath(m.Id, file);
                var info = new VersionInfo { Namespace = "Nexus", Name = m.Id.ToString(), Version = file.Version, Description = modName, WebsiteUrl = NexusClient.ModPage(m.Id) };
                var wanted = new WantedPackage
                {
                    Info = info, Source = $"nexus {m.Id} file {file.FileId}", Identity = $"nexus:{m.Id}:{file.FileId}", Explicit = true,
                    DisplayName = modName, NexusModId = m.Id, NexusFile = file,
                };
                if (!File.Exists(path) && client.IsPremium)
                {
                    ctx.Log.Info($"  downloading {file.FileName} (Premium: direct download)");
                    Http.Download(client.DownloadUri(m.Id, file.FileId, null), path, NexusClient.DownloadHosts);
                }
                if (File.Exists(path)) { Manifest.AddDependencies(path, info); wanted.Fetch = () => path; }
                else
                {
                    wanted.NeedsManualDownload = true;
                    wanted.Fetch = () => File.Exists(path) ? path : throw new InvalidOperationException($"{modName}: download it from Nexus Mods first (Mod Manager Download).");
                }
                ctx.Log.Info($"  {m.Id} \"{modName}\": file {file.FileId} \"{file.Name}\" {file.Version}" + (wanted.NeedsManualDownload ? " (needs a Mod Manager Download from the website)" : ""));
                ctx.Put(wanted);
            }
        }
    }
}
