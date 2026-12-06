using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace PackLauncher.Core
{
    /// <summary>
    /// Where Thunderstore Mod Manager / r2modman put each file of a Lethal Company package, so a profile this app
    /// fills is laid out exactly like one the manager filled. Port of r2modman's InstallRulePluginInstaller
    /// (src/installers/InstallRulePluginInstaller.ts) with Lethal Company's install rules from its ecosystem.json,
    /// and of BepInExInstaller for BepInEx-BepInExPack:
    ///
    ///   rule              file extensions   tracking
    ///   BepInEx/plugins   .dll (default)    subdir    (every file no other rule claims goes here)
    ///   BepInEx/core      -                 subdir
    ///   BepInEx/patchers  -                 subdir
    ///   BepInEx/monomod   .mm.dll           subdir
    ///   BepInEx/config    -                 none
    ///
    /// The package is walked folder by folder from its root. Files go to the rule of their extension (the longest
    /// match), else to BepInEx/plugins, and only their file NAME is kept: a file in a folder that isn't named like a rule
    /// is flattened (FSharp.Core/FSharp.Core.dll lands in BepInEx/plugins/&lt;mod&gt;/FSharp.Core.dll). A folder named like a
    /// rule's last part (plugins, core, patchers, monomod, config; any case, at any depth) is copied with everything under
    /// it, keeping its subfolders: into &lt;route&gt;/&lt;Author-Name&gt;/ (subdir) or straight into &lt;route&gt;/ (config).
    /// Other folders are walked into the same way. When two files land on the same path, the later one wins (the
    /// manager copies in folder-listing order and overwrites).
    /// </summary>
    public static class ManagerLayout
    {
        public const string BepInExPackKey = "BepInEx-BepInExPack";

        sealed class Rule
        {
            public string Route, Ext;
            public bool Subdir;
            public string Last => Route.Substring(Route.LastIndexOf('/') + 1);
        }

        static readonly Rule[] Rules =
        {
            new Rule { Route = "BepInEx/plugins", Ext = ".dll", Subdir = true },
            new Rule { Route = "BepInEx/core", Subdir = true },
            new Rule { Route = "BepInEx/patchers", Subdir = true },
            new Rule { Route = "BepInEx/monomod", Ext = ".mm.dll", Subdir = true },
            new Rule { Route = "BepInEx/config", Subdir = false },
        };

        /// <summary>The folders a subdir-tracked package owns: BepInEx/&lt;kind&gt;/&lt;Author-Name&gt;.</summary>
        public static readonly string[] SubdirRoutes = Rules.Where(r => r.Subdir).Select(r => r.Route).ToArray();

        /// <summary>A folder of the zip, built like the manager's FileTree of the extracted package.</summary>
        sealed class Node
        {
            public string Name;
            public readonly Dictionary<string, Node> Dirs = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            /// <summary>File name -> the zip entry's (safe, '/'-separated) path.</summary>
            public readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // NTFS lists a folder sorted by upper-cased name; Node's readdir returns that order.
            public IEnumerable<Node> SortedDirs => Dirs.Values.OrderBy(d => d.Name.ToUpperInvariant(), StringComparer.Ordinal);
            public IEnumerable<KeyValuePair<string, string>> SortedFiles => Files.OrderBy(f => f.Key.ToUpperInvariant(), StringComparer.Ordinal);
        }

        static Node Build(IEnumerable<string> rels)
        {
            var root = new Node { Name = "" };
            foreach (var rel in rels)
            {
                var parts = rel.Split('/');
                var n = root;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    if (!n.Dirs.TryGetValue(parts[i], out var d)) n.Dirs[parts[i]] = d = new Node { Name = parts[i] };
                    n = d;
                }
                var leaf = parts[parts.Length - 1];
                if (leaf.Length == 0) continue; // a folder entry
                if (n.Dirs.ContainsKey(leaf)) continue; // a file and a folder of the same name can't both be extracted
                n.Files[leaf] = rel;
            }
            return root;
        }

        /// <summary>One thing an install rule copies: a file (Entry set) or a whole folder (Dir set).</summary>
        sealed class Source { public string FileName, Entry; public Node Dir; }

        static Rule ForFile(string name)
        {
            var lower = name.ToLowerInvariant();
            Rule best = null;
            foreach (var r in Rules)
                if (r.Ext != null && lower.EndsWith(r.Ext) && (best == null || r.Ext.Length >= best.Ext.Length)) best = r;
            return best ?? Rules[0];
        }

        static void Walk(Node node, List<(Rule Rule, List<Source> Sources)> intent)
        {
            List<Source> For(Rule r)
            {
                foreach (var x in intent) if (x.Rule == r) return x.Sources;
                var l = new List<Source>();
                intent.Add((r, l));
                return l;
            }
            foreach (var f in node.SortedFiles) For(ForFile(f.Key)).Add(new Source { FileName = f.Key, Entry = f.Value });
            foreach (var d in node.SortedDirs)
            {
                var rule = Rules.FirstOrDefault(r => r.Last.Equals(d.Name, StringComparison.OrdinalIgnoreCase));
                if (rule != null) For(rule).Add(new Source { Dir = d });
                else Walk(d, intent);
            }
        }

        static void CopyFolder(Node dir, string dest, Dictionary<string, string> map)
        {
            foreach (var f in dir.SortedFiles) map[dest + "/" + f.Key] = f.Value;
            foreach (var d in dir.SortedDirs) CopyFolder(d, dest + "/" + d.Name, map);
        }

        /// <summary>
        /// Every file of the package and where the manager puts it: profile-relative destination ('/' separators) ->
        /// zip entry path. Throws on an unsafe path in the zip (.., drive letters, absolute paths).
        /// </summary>
        public static Dictionary<string, string> Plan(string key, IEnumerable<string> entryNames)
        {
            var rels = entryNames.Select(n => ZipSafety.SafeRelative(n)).Where(r => r != null).ToList();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var root = Build(rels);
            if (key.Equals(BepInExPackKey, StringComparison.OrdinalIgnoreCase))
            {
                // BepInExInstaller: the contents of BepInExPack/ go to the profile root, except its manifest, readme and icon.
                if (!root.Dirs.TryGetValue("BepInExPack", out var pack)) throw new InvalidDataException("BepInExPack has no BepInExPack folder.");
                foreach (var f in pack.SortedFiles)
                    if (!new[] { "manifest.json", "readme.md", "icon.png" }.Contains(f.Key.ToLowerInvariant())) map[f.Key] = f.Value;
                foreach (var d in pack.SortedDirs) CopyFolder(d, d.Name, map);
                return map;
            }
            var intent = new List<(Rule Rule, List<Source> Sources)>();
            Walk(root, intent);
            foreach (var (rule, sources) in intent)
            {
                var baseDir = rule.Subdir ? rule.Route + "/" + key : rule.Route;
                foreach (var s in sources)
                {
                    if (s.Dir == null) { map[baseDir + "/" + s.FileName] = s.Entry; continue; }
                    foreach (var f in s.Dir.SortedFiles) map[baseDir + "/" + f.Key] = f.Value;
                    foreach (var d in s.Dir.SortedDirs) CopyFolder(d, baseDir + "/" + d.Name, map);
                }
            }
            return map;
        }

        public static Dictionary<string, string> Plan(string key, string zipPath)
        {
            using (var zip = ZipFile.OpenRead(zipPath)) return Plan(key, zip.Entries.Select(e => e.FullName));
        }

        public static bool IsConfig(string dest) => dest.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Writes the package into the profile the way the manager does. Config files are written too (the manager
        /// overwrites them as well; the pack's config.zip is applied afterwards). disabled: subdir files get ".old"
        /// appended, as the manager does for a disabled mod. Returns how many files were written.
        /// </summary>
        public static int Install(string profileDir, string key, string zipPath, bool disabled, Log log = null)
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var plan = Plan(key, zip.Entries.Select(e => e.FullName));
                var byRel = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in zip.Entries) { var r = ZipSafety.SafeRelative(e.FullName); if (r != null) byRel[r] = e; }
                int n = 0;
                foreach (var kv in plan)
                {
                    var dest = kv.Key;
                    if (disabled && !IsConfig(dest) && !key.Equals(BepInExPackKey, StringComparison.OrdinalIgnoreCase) && !dest.EndsWith(".old", StringComparison.OrdinalIgnoreCase)) dest += ".old";
                    var full = ZipSafety.Inside(profileDir, dest);
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    byRel[kv.Value].ExtractToFile(full, true);
                    n++;
                }
                return n;
            }
        }

        /// <summary>
        /// Removes a package the way the manager's uninstall does: every BepInEx/&lt;folder&gt;/&lt;Author-Name&gt; folder.
        /// Config files stay (the manager leaves them too). BepInExPack is never removed.
        /// </summary>
        public static bool Uninstall(string profileDir, string key)
        {
            var bep = Path.Combine(profileDir, "BepInEx");
            if (!Directory.Exists(bep)) return false;
            bool any = false;
            foreach (var sub in Directory.GetDirectories(bep))
            {
                var dir = Path.Combine(sub, key);
                if (Directory.Exists(dir)) { Directory.Delete(dir, true); any = true; }
            }
            return any;
        }

        /// <summary>Whether any of the package's folders is in the profile (a quick "is it really installed" check).</summary>
        public static bool HasFolder(string profileDir, string key)
        {
            if (key.Equals(BepInExPackKey, StringComparison.OrdinalIgnoreCase))
                return File.Exists(Path.Combine(profileDir, "BepInEx", "core", "BepInEx.Preloader.dll")) && File.Exists(Path.Combine(profileDir, "winhttp.dll"));
            return SubdirRoutes.Any(r => Directory.Exists(Path.Combine(profileDir, r.Replace('/', '\\'), key)));
        }
    }
}
