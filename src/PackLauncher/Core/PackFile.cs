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
                // owner/repo/packs/friends means packs/friends.json
                if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) file += ".json";
                if (file.Split('/').Concat(new[] { m.Groups[1].Value, m.Groups[2].Value }).Any(p => p.Trim('.').Length == 0)) throw new FormatException("Bad path in pack name.");
                var slug = Sanitize(m.Groups[1].Value + "_" + m.Groups[2].Value + (m.Groups[3].Value.Length > 0 ? "_" + Path.GetFileNameWithoutExtension(file) : ""));
                return new PackLocation { Input = t, Url = $"https://raw.githubusercontent.com/{m.Groups[1].Value}/{m.Groups[2].Value}/HEAD/{file}", Slug = slug };
            }
            if (File.Exists(t))
            {
                var full = Path.GetFullPath(t);
                return new PackLocation { Input = t, LocalPath = full, Slug = "local_" + Sanitize(Path.GetFileNameWithoutExtension(full)) + "-" + ShortHash(full.ToLowerInvariant()) };
            }
            throw new FormatException($"\"{t}\" is not a pack name (owner/repo or owner/repo/path/to/pack), a URL, or a file on this computer.");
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
