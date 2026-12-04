using System;
using System.Collections.Generic;
using System.Linq;

namespace PackLauncher.Core
{
    public enum TreeKind { Source, Mod, Dependency, Replaced, Overridden, Missing, Cycle, Error, Info }

    /// <summary>One line of the pack view.</summary>
    public sealed class PackTreeNode
    {
        public string Text;
        public TreeKind Kind;
        /// <summary>Which source (from 0) and which entry of it (from 0; -1 = the source itself, or an entry not editable on its own).</summary>
        public int Source = -1, Item = -1;
        public WantedPackage Package;
        public List<PackTreeNode> Children = new List<PackTreeNode>();
        public override string ToString() => Text;
    }

    /// <summary>
    /// Builds the pack view's tree from a resolution (Resolver.Resolve: nothing is installed). Top level: one node per
    /// source, then one per mod the pack names, at the version the resolver picked. Under each mod: its dependencies,
    /// each at the version the resolver picked for the whole pack, and their dependencies under them, recursively.
    /// A dependency that several mods need appears under each of them; a dependency already on the path above
    /// (a cycle) is shown once more, marked, without children.
    /// </summary>
    public static class PackTree
    {
        /// <summary>Stops a huge pack from making a tree the window can't show.</summary>
        public const int MaxNodes = 40000;

        /// <summary>
        /// Resolves the document like the installer's dry run (downloads only into the cache, installs nothing) and builds
        /// its tree. A source that fails shows its error instead of the whole view failing.
        /// </summary>
        public static List<PackTreeNode> Load(PackDocument doc, Log log, Func<NexusClient> nexus)
        {
            Pack pack;
            try { pack = doc.ToPack(); }
            catch (FormatException e) { return new List<PackTreeNode> { new PackTreeNode { Kind = TreeKind.Error, Text = "The pack isn't valid yet: " + e.Message } }; }
            return Build(pack, Resolver.Resolve(pack, log, nexus, null, keepGoing: true));
        }

        public static List<PackTreeNode> Build(Pack pack, Resolution res)
        {
            int budget = MaxNodes;
            var roots = new List<PackTreeNode>();
            for (int s = 0; s < pack.Sources.Count; s++)
            {
                var src = pack.Sources[s];
                var put = s < res.BySource.Count ? res.BySource[s] : null;
                var node = new PackTreeNode { Kind = TreeKind.Source, Source = s, Text = $"{s + 1}. {SourceTitle(src, put)}" };
                roots.Add(node);
                if (res.Errors.TryGetValue(s, out var err)) node.Children.Add(new PackTreeNode { Kind = TreeKind.Error, Source = s, Text = "Could not resolve this source: " + err });

                var entries = Entries(src);
                if (src is ThunderstoreCodeSource)
                {
                    foreach (var p in put ?? new List<WantedPackage>()) node.Children.Add(ModNode(pack, res, p, null, s, -1, ref budget));
                    continue;
                }
                bool matched = put != null && put.Count == entries.Count;
                for (int i = 0; i < entries.Count; i++)
                    node.Children.Add(matched
                        ? ModNode(pack, res, put[i], Suffix(src, i), s, i, ref budget)
                        : new PackTreeNode { Kind = TreeKind.Missing, Source = s, Item = i, Text = entries[i] + "  (not resolved)" });
            }
            if (res.Errors.TryGetValue(-1, out var depErr))
                roots.Add(new PackTreeNode { Kind = TreeKind.Error, Text = "Could not resolve every dependency: " + depErr });
            if (pack.Replaces.Count > 0)
            {
                var rep = new PackTreeNode { Kind = TreeKind.Info, Text = $"Replacements ({pack.Replaces.Count})" };
                foreach (var kv in pack.Replaces.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    rep.Children.Add(res.Packages.ContainsKey(kv.Value)
                        ? new PackTreeNode { Kind = TreeKind.Replaced, Text = $"{kv.Key} -> {kv.Value} (replaces): mods that need {kv.Key} get {kv.Value}" }
                        : new PackTreeNode { Kind = TreeKind.Missing, Text = $"{kv.Key} -> {kv.Value} (replaces), but {kv.Value} isn't in the pack: {kv.Key} is installed instead" });
                roots.Add(rep);
            }
            return roots;
        }

        static string SourceTitle(ISource src, List<WantedPackage> put)
        {
            switch (src)
            {
                case ThunderstoreCodeSource c: return $"Thunderstore profile code {c.Code}" + (put != null ? $" ({put.Count} mods)" : "");
                case ThunderstoreSource t: return $"Thunderstore ({Count(t.Mods.Count)})";
                case GitHubSource g: return $"GitHub releases ({Count(g.Repos.Count)})";
                case UrlSource u: return $"Direct links ({Count(u.Mods.Count)})";
                case NexusSource n: return $"Nexus Mods ({Count(n.Mods.Count)})";
                default: return src.Type;
            }
        }

        static string Count(int n) => n == 1 ? "1 mod" : n + " mods";

        /// <summary>What the pack file says for each entry, in the file's order (empty for a profile code).</summary>
        public static List<string> Entries(ISource src)
        {
            switch (src)
            {
                case ThunderstoreSource t: return t.Mods.Select(m => m.Version == null ? m.Key + " (latest)" : m.ToString()).ToList();
                case GitHubSource g: return g.Repos.Select(r => r.Tag == null ? r.Slug + " (latest release)" : r.ToString()).ToList();
                case UrlSource u: return u.Mods.Select(m => $"{m.Id.Key} {m.Version}  {m.Url}").ToList();
                case NexusSource n: return n.Mods.Select(m => $"Nexus mod {m.Id}" + (m.File != null ? $" file {m.File}" : "")).ToList();
                default: return new List<string>();
            }
        }

        /// <summary>What the pack says about an entry, when the resolved name and version don't already say it.</summary>
        static string Suffix(ISource src, int i)
        {
            switch (src)
            {
                case ThunderstoreSource t: return t.Mods[i].Version == null ? "(latest)" : null;
                case GitHubSource g: return g.Repos[i].Tag == null ? $"[{g.Repos[i].Slug}, latest release]" : $"[{g.Repos[i]}]";
                case UrlSource u: return $"[{new Uri(u.Mods[i].Url).Host}" + (u.Mods[i].Sha256 != null ? ", SHA-256 checked]" : "]");
                case NexusSource n: return $"[Nexus mod {n.Mods[i].Id}" + (n.Mods[i].File != null ? $" file {n.Mods[i].File}]" : ", latest main file]");
                default: return null;
            }
        }

        static PackTreeNode ModNode(Pack pack, Resolution res, WantedPackage p, string suffix, int s, int i, ref int budget)
        {
            budget--;
            var text = $"{p.Key} {p.Version}";
            if (p.DisplayName != null) text += $" \"{p.DisplayName}\"";
            if (suffix != null) text += "  " + suffix;
            if (p.NeedsManualDownload) text += "  (download it from Nexus Mods to see its dependencies)";
            var node = new PackTreeNode { Kind = TreeKind.Mod, Source = s, Item = i, Package = p, Text = text };
            if (res.Packages.TryGetValue(p.Key, out var winner) && !ReferenceEquals(winner, p))
            {
                node.Kind = TreeKind.Overridden;
                node.Text += $"  (not installed: a later source has {winner.Key} {winner.Version})";
                return node;
            }
            var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { p.Key };
            AddDeps(pack, res, node, p, path, ref budget);
            return node;
        }

        static void AddDeps(Pack pack, Resolution res, PackTreeNode parent, WantedPackage p, HashSet<string> path, ref int budget)
        {
            foreach (var dep in p.Info.Dependencies)
            {
                if (budget <= 0) { parent.Children.Add(new PackTreeNode { Kind = TreeKind.Info, Text = $"... (the tree stops at {MaxNodes} lines)" }); return; }
                budget--;
                if (!PackageId.TryParse(dep, out var id, out _) || id.Version == null)
                {
                    parent.Children.Add(new PackTreeNode { Kind = TreeKind.Missing, Text = $"{dep}  (odd dependency: ignored)" });
                    continue;
                }
                var key = id.Key;
                string prefix = "";
                var kind = TreeKind.Dependency;
                var replacement = Resolver.Replacement(res, key);
                if (replacement != null) { prefix = key + " -> "; key = replacement; kind = TreeKind.Replaced; }
                if (!res.Packages.TryGetValue(key, out var got))
                {
                    parent.Children.Add(new PackTreeNode { Kind = TreeKind.Missing, Text = $"{prefix}{key} {id.Version}  (not resolved)" });
                    continue;
                }
                var text = $"{prefix}{got.Key} {got.Version}";
                if (replacement != null) text += " (replaces)";
                else if (got.Version != id.Version) text += $" (asks for {id.Version})";
                if (got.Explicit) text += "  [in the pack]";
                var node = new PackTreeNode { Kind = kind, Package = got, Text = text };
                parent.Children.Add(node);
                if (!path.Add(got.Key)) { node.Kind = TreeKind.Cycle; node.Text += "  (cycle: already above)"; continue; }
                AddDeps(pack, res, node, got, path, ref budget);
                path.Remove(got.Key);
            }
        }

        /// <summary>The tree as indented text (two spaces a level): for the test tool and for copying.</summary>
        public static string ToText(IEnumerable<PackTreeNode> nodes)
        {
            var sb = new System.Text.StringBuilder();
            void Walk(PackTreeNode n, int level)
            {
                sb.Append(' ', level * 2).Append(n.Text).Append('\n');
                foreach (var c in n.Children) Walk(c, level + 1);
            }
            foreach (var n in nodes) Walk(n, 0);
            return sb.ToString();
        }
    }
}
