using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PackLauncher.Core
{
    /// <summary>A Thunderstore-style identifier: Namespace-Name, optionally with -major.minor.patch.</summary>
    public sealed class PackageId
    {
        public string Namespace { get; }
        public string Name { get; }
        public string Version { get; }   // null = latest
        public string Key => Namespace + "-" + Name;

        public PackageId(string ns, string name, string version) { Namespace = ns; Name = name; Version = version; }

        static readonly Regex Part = new Regex(@"^[A-Za-z0-9_.]+$");
        static readonly Regex Ver = new Regex(@"^\d+\.\d+\.\d+$");

        /// <summary>"Author-Mod" or "Author-Mod-1.2.3". Thunderstore namespaces and names never contain '-'.</summary>
        public static PackageId Parse(string text)
        {
            if (!TryParse(text, out var id, out var error)) throw new FormatException(error);
            return id;
        }

        public static bool TryParse(string text, out PackageId id, out string error)
        {
            id = null; error = null;
            var t = (text ?? "").Trim();
            var parts = t.Split('-');
            if ((parts.Length == 2 || parts.Length == 3) && parts.Take(2).All(p => Part.IsMatch(p)) && (parts.Length == 2 || Ver.IsMatch(parts[2])))
            {
                id = new PackageId(parts[0], parts[1], parts.Length == 3 ? parts[2] : null);
                return true;
            }
            error = $"\"{text}\" is not a Thunderstore mod id (expected Author-Mod or Author-Mod-1.2.3)";
            return false;
        }

        public override string ToString() => Version == null ? Key : Key + "-" + Version;
    }

    public static class Versions
    {
        /// <summary>Compares dotted numeric versions (1.10.0 > 1.9.3).</summary>
        public static int Compare(string a, string b)
        {
            var pa = (a ?? "0").Split('.'); var pb = (b ?? "0").Split('.');
            for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
            {
                long x = i < pa.Length && long.TryParse(pa[i], out var xa) ? xa : 0;
                long y = i < pb.Length && long.TryParse(pb[i], out var yb) ? yb : 0;
                if (x != y) return x.CompareTo(y);
            }
            return 0;
        }
    }

    public abstract class PackSource
    {
        public abstract string Type { get; }
        /// <summary>One line per thing this source will download from, for the "sources" confirmation.</summary>
        public abstract IEnumerable<string> Describe();
    }

    public sealed class ThunderstoreCodeSource : PackSource
    {
        public override string Type => "thunderstore-code";
        public string Code;
        public override IEnumerable<string> Describe() { yield return $"Thunderstore profile code {Code} (its mods and settings, from thunderstore.io)"; }
    }

    public sealed class ThunderstoreSource : PackSource
    {
        public override string Type => "thunderstore";
        public List<PackageId> Mods = new List<PackageId>();
        public override IEnumerable<string> Describe() => Mods.Select(m => $"Thunderstore: {m} " + (m.Version == null ? "(latest)" : "") + $"  https://thunderstore.io/c/lethal-company/p/{m.Namespace}/{m.Name}/");
    }

    public sealed class GitHubRepo
    {
        public string Owner, Repo, Tag; // Tag null = latest release
        public string Slug => Owner + "/" + Repo;
        public override string ToString() => Tag == null ? Slug : Slug + "@" + Tag;
    }

    public sealed class GitHubSource : PackSource
    {
        public override string Type => "github";
        public List<GitHubRepo> Repos = new List<GitHubRepo>();
        public override IEnumerable<string> Describe() => Repos.Select(r => $"GitHub release: {r} " + (r.Tag == null ? "(latest)" : "") + $"  https://github.com/{r.Slug}/releases");
    }

    public sealed class Pack
    {
        public string Name;
        public string Description;
        public List<PackSource> Sources = new List<PackSource>();

        /// <summary>The whole list of sources, as shown to the user before the first install.</summary>
        public List<string> DescribeSources() => Sources.SelectMany(s => s.Describe()).ToList();

        /// <summary>Changes whenever the set of places the pack downloads from changes (used to ask again).</summary>
        public string SourcesFingerprint() => string.Join("\n", DescribeSources());
    }

    public static class PackParser
    {
        static readonly Regex GhPart = new Regex(@"^[A-Za-z0-9_.-]+$");
        static readonly Regex CodePattern = new Regex(@"^[A-Za-z0-9-]{8,64}$");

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
                switch (type)
                {
                    case "thunderstore-code":
                        var code = (Json.Str(so, "code") ?? "").Trim();
                        if (!CodePattern.IsMatch(code)) throw new FormatException($"Source {n}: \"code\" must be a Thunderstore profile code.");
                        pack.Sources.Add(new ThunderstoreCodeSource { Code = code });
                        break;
                    case "thunderstore":
                        var ts = new ThunderstoreSource();
                        foreach (var m in Strings(so, "mods", n)) ts.Mods.Add(PackageId.TryParse(m, out var id, out var err) ? id : throw new FormatException($"Source {n}: {err}"));
                        pack.Sources.Add(ts);
                        break;
                    case "github":
                        var gs = new GitHubSource();
                        foreach (var r in Strings(so, "repos", n)) gs.Repos.Add(ParseRepo(r, n));
                        pack.Sources.Add(gs);
                        break;
                    case null:
                        throw new FormatException($"Source {n} has no \"type\".");
                    default:
                        throw new FormatException($"Source {n} has type \"{type}\", which this version of {AppInfo.Name} ({AppInfo.Version}) doesn't know. A newer version may.");
                }
            }
            return pack;
        }

        static List<string> Strings(IDictionary<string, object> so, string key, int n)
        {
            if (!so.TryGetValue(key, out var v) || !(Json.AsList(v) is System.Collections.IList l) || l.Count == 0)
                throw new FormatException($"Source {n} needs a non-empty \"{key}\" list.");
            var result = new List<string>();
            foreach (var x in l)
            {
                if (!(x is string str)) throw new FormatException($"Source {n}: every entry in \"{key}\" must be a string.");
                result.Add(str.Trim());
            }
            return result;
        }

        public static GitHubRepo ParseRepo(string text, int n = 0)
        {
            var t = text.Trim();
            string tag = null;
            int at = t.IndexOf('@');
            if (at >= 0) { tag = t.Substring(at + 1); t = t.Substring(0, at); if (tag.Length == 0 || tag.Contains("/") || tag.Contains("..")) throw new FormatException($"Source {n}: bad release tag in \"{text}\"."); }
            var parts = t.Split('/');
            if (parts.Length != 2 || !GhPart.IsMatch(parts[0]) || !GhPart.IsMatch(parts[1]) || parts.Any(p => p == "." || p == ".."))
                throw new FormatException($"Source {n}: \"{text}\" is not a GitHub repo (expected owner/repo or owner/repo@tag).");
            return new GitHubRepo { Owner = parts[0], Repo = parts[1], Tag = tag };
        }
    }

    /// <summary>What the user typed in the pack box: a GitHub short name, a URL, or (for testing) a local file.</summary>
    public sealed class PackLocation
    {
        public string Input;
        public string Url;        // null for local files
        public string LocalPath;  // null for URLs
        public string Slug;       // folder name for the profile

        static readonly Regex Short = new Regex(@"^([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)((?:/[A-Za-z0-9_.-]+)*)$");

        public static PackLocation Parse(string input)
        {
            var t = (input ?? "").Trim().Trim('"');
            if (t.Length == 0) throw new FormatException("Type a pack name, e.g. 9-7-8/LC_FriendsPack.");
            if (t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                var uri = new Uri(t);
                if (!Http.IsAllowed(uri)) throw new FormatException($"Pack URLs must be https links to GitHub (raw.githubusercontent.com) or Thunderstore, not {uri.Host}.");
                var name = Path.GetFileNameWithoutExtension(uri.AbsolutePath.TrimEnd('/'));
                var segs = uri.AbsolutePath.Trim('/').Split('/');
                // raw.githubusercontent.com/owner/repo/branch/pack.json -> owner_repo
                if (uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) && segs.Length >= 2) name = segs[0] + "_" + segs[1] + (name == "pack" ? "" : "_" + name);
                return new PackLocation { Input = t, Url = t, Slug = Sanitize(name) + "-" + ShortHash(t) };
            }
            var m = Short.Match(t);
            if (m.Success && !File.Exists(t))
            {
                var file = m.Groups[3].Value.Length > 0 ? m.Groups[3].Value.TrimStart('/') : "pack.json";
                if (file.Split('/').Concat(new[] { m.Groups[1].Value, m.Groups[2].Value }).Any(p => p.Trim('.').Length == 0)) throw new FormatException("Bad path in pack name.");
                var slug = Sanitize(m.Groups[1].Value + "_" + m.Groups[2].Value + (m.Groups[3].Value.Length > 0 ? "_" + Path.GetFileNameWithoutExtension(file) : ""));
                return new PackLocation { Input = t, Url = $"https://raw.githubusercontent.com/{m.Groups[1].Value}/{m.Groups[2].Value}/HEAD/{file}", Slug = slug };
            }
            if (File.Exists(t))
            {
                var full = Path.GetFullPath(t);
                return new PackLocation { Input = t, LocalPath = full, Slug = "local_" + Sanitize(Path.GetFileNameWithoutExtension(full)) + "-" + ShortHash(full.ToLowerInvariant()) };
            }
            throw new FormatException($"\"{t}\" is not a pack name (owner/repo), a URL, or a file on this computer.");
        }

        public static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in s) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            var r = sb.ToString().Trim('.');
            if (r.Length == 0) r = "pack";
            return r.Length > 60 ? r.Substring(0, 60) : r;
        }

        static string ShortHash(string s)
        {
            using (var sha = System.Security.Cryptography.SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 8).ToLowerInvariant();
        }
    }
}
