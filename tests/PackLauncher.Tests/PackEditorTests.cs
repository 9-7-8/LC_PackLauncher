using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PackLauncher.Core;
using static PackLauncher.Tests.Program;

namespace PackLauncher.Tests
{
    /// <summary>The pack view's dependency tree and the pack editor's load / edit / save. No network.</summary>
    static class PackEditorTests
    {
        public static void Run()
        {
            TreeTests();
            ResolverBySource();
            RoundTrip();
            Edits();
            RepoPacksRoundTrip();
        }

        static WantedPackage Fake(string key, string version, bool isExplicit, params string[] deps)
        {
            var id = PackageId.Parse(key);
            return new WantedPackage { Info = new VersionInfo { Namespace = id.Namespace, Name = id.Name, Version = version, Dependencies = deps.ToList() }, Explicit = isExplicit, Source = isExplicit ? "test" : "dependency" };
        }

        static PackTreeNode Find(IEnumerable<PackTreeNode> nodes, Func<PackTreeNode, bool> match) =>
            nodes.Select(n => match(n) ? n : Find(n.Children, match)).FirstOrDefault(n => n != null);

        static int CountAll(IEnumerable<PackTreeNode> nodes, Func<PackTreeNode, bool> match) =>
            nodes.Sum(n => (match(n) ? 1 : 0) + CountAll(n.Children, match));

        /// <summary>A resolution as the resolver would leave it, built by hand.</summary>
        static Resolution FakeResolution(Pack pack, params WantedPackage[][] bySource)
        {
            var res = new Resolution { Pack = pack };
            foreach (var list in bySource)
            {
                res.BySource.Add(list?.ToList());
                if (list != null) foreach (var p in list) res.Packages[p.Key] = p;
            }
            return res;
        }

        static void TreeTests()
        {
            var pack = PackParser.Parse(@"{""sources"":[
                {""type"":""thunderstore"",""mods"":[""Mod-A-1.0.0"",""Mod-B""]},
                {""type"":""github"",""repos"":[""9-7-8/LC_Fork@v81.1.0"",""9-7-8/LC_Other""]}],
              ""replaces"":{""no00ob-LCSoundTool"":""9_7_8-LCSoundTool_v81_Fork""}}");
            var lib = Fake("Evaisa-LethalLib", "1.2.0", false, "Evaisa-HookGenPatcher-0.0.5");
            var hook = Fake("Evaisa-HookGenPatcher", "0.0.5", false);
            var a = Fake("Mod-A", "1.0.0", true, "Evaisa-LethalLib-1.1.0", "no00ob-LCSoundTool-1.5.1");
            var b = Fake("Mod-B", "2.0.0", true, "Evaisa-LethalLib-1.2.0", "Cyc-One-1.0.0");
            var fork = Fake("9_7_8-LCSoundTool_v81_Fork", "81.1.0", true, "Evaisa-LethalLib-1.0.0");
            var other = Fake("9_7_8-Other", "0.3.0", true, "Missing-Thing-1.0.0", "notanid");
            var c1 = Fake("Cyc-One", "1.0.0", false, "Cyc-Two-1.0.0");
            var c2 = Fake("Cyc-Two", "1.0.0", false, "Cyc-One-1.0.0");
            var res = FakeResolution(pack, new[] { a, b }, new[] { fork, other });
            foreach (var p in new[] { lib, hook, c1, c2 }) res.Packages[p.Key] = p;
            var tree = PackTree.Build(pack, res);
            var text = PackTree.ToText(tree);

            Check(tree.Count == 3 && tree[0].Kind == TreeKind.Source && tree[1].Kind == TreeKind.Source, "one node per source, plus replacements");
            Check(tree[0].Text.StartsWith("1. Thunderstore (2 mods)") && tree[1].Text.StartsWith("2. GitHub releases (2 mods)"), "sources labelled");
            Check(tree[0].Children[0].Text == "Mod-A 1.0.0" && tree[0].Children[1].Text == "Mod-B 2.0.0  (latest)", "mods with resolved versions, latest marked");
            Check(tree[1].Children[0].Text.StartsWith("9_7_8-LCSoundTool_v81_Fork 81.1.0  [9-7-8/LC_Fork@v81.1.0]"), "github mod shows its repo and tag");
            Check(tree[1].Children[1].Text.Contains("[9-7-8/LC_Other, latest release]"), "github latest release marked");
            Check(tree[0].Children[1].Source == 0 && tree[0].Children[1].Item == 1 && tree[1].Children[0].Source == 1 && tree[1].Children[0].Item == 0, "mods know their entry (for editing)");

            // the same dependency under every mod that needs it, at the version the resolver picked
            Check(CountAll(tree, n => n.Package == lib) == 4, "LethalLib under each mod that needs it (Mod-A, Mod-B, the fork, and the fork again as Mod-A's replacement)");
            Check(CountAll(tree, n => n.Package == hook) == 4, "and HookGenPatcher under each of those, one level deeper");
            var aLib = tree[0].Children[0].Children[0];
            Check(aLib.Text == "Evaisa-LethalLib 1.2.0 (asks for 1.1.0)" && aLib.Kind == TreeKind.Dependency, "resolved version, and what was asked for");
            Check(aLib.Children.Count == 1 && aLib.Children[0].Text == "Evaisa-HookGenPatcher 0.0.5", "dependencies of dependencies indented under them");
            Check(text.Contains("\n    Evaisa-LethalLib 1.2.0 (asks for 1.1.0)\n      Evaisa-HookGenPatcher 0.0.5\n"), "text form indents two spaces a level");

            // replacement
            var rep = tree[0].Children[0].Children[1];
            Check(rep.Kind == TreeKind.Replaced && rep.Text == "no00ob-LCSoundTool -> 9_7_8-LCSoundTool_v81_Fork 81.1.0 (replaces)  [in the pack]", "replacement shown as original -> fork");
            Check(rep.Children.Count == 1 && rep.Children[0].Package == lib, "the fork's own dependencies under it");
            Check(tree[2].Text == "Replacements (1)" && tree[2].Children[0].Kind == TreeKind.Replaced, "replacements listed");

            // cycle: shown once more, marked, no children
            var cyc = Find(tree, n => n.Kind == TreeKind.Cycle);
            Check(cyc != null && cyc.Text.StartsWith("Cyc-One 1.0.0") && cyc.Text.EndsWith("(cycle: already above)") && cyc.Children.Count == 0, "cycle guarded");

            // not resolved / odd
            var otherNode = tree[1].Children[1];
            Check(otherNode.Children.Count == 2 && otherNode.Children.All(c => c.Kind == TreeKind.Missing), "missing and odd dependencies marked");

            // overridden by a later source; a failed source
            var pack2 = PackParser.Parse(@"{""sources"":[{""type"":""thunderstore"",""mods"":[""9_7_8-ColliderFix-0.1.0""]},{""type"":""github"",""repos"":[""9-7-8/LC_ColliderFix""]},{""type"":""github"",""repos"":[""x/y""]}]}");
            var early = Fake("9_7_8-ColliderFix", "0.1.0", true);
            var late = Fake("9_7_8-ColliderFix", "0.1.1", true);
            var res2 = FakeResolution(pack2, new[] { early }, new[] { late }, null);
            res2.Errors[2] = "no release";
            var tree2 = PackTree.Build(pack2, res2);
            Check(tree2[0].Children[0].Kind == TreeKind.Overridden && tree2[0].Children[0].Text.Contains("a later source has 9_7_8-ColliderFix 0.1.1"), "overridden entry marked");
            Check(tree2[1].Children[0].Kind == TreeKind.Mod, "the later one is the mod");
            Check(tree2[2].Children[0].Kind == TreeKind.Error && tree2[2].Children[0].Text.Contains("no release") && tree2[2].Children[1].Text == "x/y (latest release)  (not resolved)", "failed source shows its error and its entries");

            // a profile code's mods are listed under it, not editable one by one
            var pack3 = PackParser.Parse(@"{""sources"":[{""type"":""thunderstore-code"",""code"":""019e526e-fdb3-54bc-4738-504a7483c583""}]}");
            var tree3 = PackTree.Build(pack3, FakeResolution(pack3, new[] { Fake("A-B", "1.0.0", true), Fake("C-D", "1.0.0", true) }));
            Check(tree3[0].Text.EndsWith("(2 mods)") && tree3[0].Children.Count == 2 && tree3[0].Children.All(n => n.Item == -1), "profile code mods");

            // an invalid document shows why instead of a tree
            var empty = PackDocument.Parse(@"{""name"":""x"",""sources"":[]}");
            var tree4 = PackTree.Load(empty, new Log(), null);
            Check(tree4.Count == 1 && tree4[0].Kind == TreeKind.Error, "invalid pack shows its error");
        }

        sealed class FakeSource : ISource
        {
            public WantedPackage[] Put; public bool Fail;
            public string Type => "fake";
            public bool ThunderstoreOnly => false;
            public IEnumerable<string> Describe() { yield break; }
            public void Resolve(ResolveContext ctx)
            {
                if (Fail) throw new InvalidDataException("boom");
                foreach (var p in Put) ctx.Put(p);
            }
        }

        /// <summary>The resolver remembers which source put which package; keepGoing (pack view only) notes a failing source and goes on.</summary>
        static void ResolverBySource()
        {
            var a = Fake("Mod-A", "1.0.0", true, "Mod-B-1.0.0");
            var b = Fake("Mod-B", "1.0.0", true);
            var pack = new Pack();
            pack.Sources.Add(new FakeSource { Put = new[] { a, b } });
            pack.Sources.Add(new FakeSource { Fail = true });
            pack.Sources.Add(new FakeSource { Put = new[] { Fake("Mod-C", "1.0.0", true) } });
            Throws<InvalidDataException>(() => Resolver.Resolve(pack, new Log(), null), "installs stop on any error");
            var res = Resolver.Resolve(pack, new Log(), null, keepGoing: true);
            Check(res.BySource.Count == 3 && res.BySource[0].SequenceEqual(new[] { a, b }) && res.BySource[1] == null && res.BySource[2].Count == 1, "packages by source");
            Check(res.Errors.Count == 1 && res.Errors[1] == "boom", "failed source noted");
            Check(res.Packages.Count == 3, "the other sources still resolved");
        }

        const string Sample = "{\n" +
            "  \"name\": \"Friends \\\"Pack\\\"\",\n" +
            "  \"description\": \"Fridays – café\\nline two\",\n" +
            "  \"x-notes\": {\n" +
            "    \"count\": 3,\n" +
            "    \"ratio\": 1.50,\n" +
            "    \"flag\": true,\n" +
            "    \"none\": null,\n" +
            "    \"empty\": [],\n" +
            "    \"obj\": {}\n" +
            "  },\n" +
            "  \"sources\": [\n" +
            "    {\n" +
            "      \"type\": \"thunderstore\",\n" +
            "      \"mods\": [\n" +
            "        \"Evaisa-LethalLib-1.2.0\",\n" +
            "        \"AinaVT-LethalConfig\"\n" +
            "      ]\n" +
            "    },\n" +
            "    {\n" +
            "      \"type\": \"url\",\n" +
            "      \"mods\": [\n" +
            "        {\n" +
            "          \"url\": \"https://github.com/9-7-8/LC_ColliderFix/releases/download/v0.1.0/ColliderFix-0.1.0.zip\",\n" +
            "          \"name\": \"9_7_8-ColliderFix\",\n" +
            "          \"version\": \"0.1.0\",\n" +
            "          \"future-field\": \"kept\"\n" +
            "        }\n" +
            "      ]\n" +
            "    }\n" +
            "  ],\n" +
            "  \"replaces\": {\n" +
            "    \"no00ob-LCSoundTool\": \"9_7_8-LCSoundTool_v81_Fork\"\n" +
            "  },\n" +
            "  \"zz-last\": \"stays last\"\n" +
            "}\n";

        static void RoundTrip()
        {
            var doc = PackDocument.Parse(Sample);
            Check(doc.ToJson() == Sample, "load + save gives the same text (order, unknown fields, numbers, escapes, non-ASCII)");
            Check(doc.Name == "Friends \"Pack\"" && doc.Description.Contains("\n"), "name and description read");
            Check(PackDocument.Parse(doc.ToJson()).ToJson() == Sample, "stable on a second round");
            var compact = PackDocument.Parse("{\"sources\":[{\"type\":\"github\",\"repos\":[\"a/b\"]}],\"name\":\"N\"}\n");
            Check(compact.ToJson() == "{\n  \"sources\": [\n    {\n      \"type\": \"github\",\n      \"repos\": [\n        \"a/b\"\n      ]\n    }\n  ],\n  \"name\": \"N\"\n}\n", "compact file written in the repo's layout, field order kept");
            var noFinal = Sample.TrimEnd('\n');
            Check(PackDocument.Parse(noFinal).ToJson() == noFinal, "a file without a final line end stays without one");
            var crlf = Sample.Replace("\n", "\r\n");
            Check(PackDocument.Parse(crlf).ToJson() == crlf, "CRLF line ends kept");
            Throws<FormatException>(() => PackDocument.Parse("not json"), "bad json refused");
            Throws<FormatException>(() => PackDocument.Parse("[1]"), "array root refused");
        }

        static void Edits()
        {
            var doc = PackDocument.Parse(Sample);
            doc.Name = "Renamed";
            doc.Description = "New description";
            var order = string.Join(",", doc.Root.Fields.Select(f => f.Key));
            Check(order == "name,description,x-notes,sources,replaces,zz-last", "editing name/description keeps the field order");

            // Thunderstore: new mod, version change of an existing one, duplicates and bad ids refused
            Check(doc.AddMod("Rune580-LethalCompany_InputUtils-0.7.14").StartsWith("Added Thunderstore"), "add thunderstore mod");
            Check(doc.Entry(0, 2) == "Rune580-LethalCompany_InputUtils-0.7.14", "appended to the thunderstore source");
            Check(doc.AddMod("ainavt-lethalconfig-1.4.6").Contains("version changed"), "adding a mod that's there changes its version");
            Check(doc.Entry(0, 1) == "ainavt-lethalconfig-1.4.6" && doc.Sources.Count == 2, "changed in place, nothing added");
            Throws<FormatException>(() => doc.AddMod("Evaisa-LethalLib-1.2.0"), "same mod and version refused");
            Throws<FormatException>(() => doc.AddMod("NotAMod"), "bad thunderstore id refused");
            Throws<FormatException>(() => doc.AddMod("A-B-1.2"), "bad version refused");
            Throws<FormatException>(() => doc.AddMod("  "), "empty refused");

            // GitHub: no github source yet, so a new one goes last (later sources win)
            Check(doc.AddMod("9-7-8/LC_CrewExpendable@v0.1.2").StartsWith("Added GitHub"), "add github release");
            Check(doc.SourceType(2) == "github" && doc.Entry(2, 0) == "9-7-8/LC_CrewExpendable@v0.1.2", "new github source at the end");
            doc.AddMod("9-7-8/LC_ModForks@LCSoundTool_v81_Fork-v81.1.0");
            doc.AddMod("9-7-8/LC_ModForks@CustomSounds_v81_Fork-v81.1.0");
            Check(doc.Entry(2, 2) == "9-7-8/LC_ModForks@CustomSounds_v81_Fork-v81.1.0", "one repo, several tags (LC_ModForks)");
            Throws<FormatException>(() => doc.AddMod("9-7-8/lc_crewexpendable@v0.1.2"), "same repo and tag refused");
            Throws<FormatException>(() => doc.AddMod("not a/repo"), "bad repo refused");

            // versions
            Check(doc.SetVersion(2, 0, "v0.1.3").Contains("v0.1.2 -> v0.1.3") && doc.Entry(2, 0) == "9-7-8/LC_CrewExpendable@v0.1.3", "github tag changed");
            doc.SetVersion(2, 0, "");
            Check(doc.Entry(2, 0) == "9-7-8/LC_CrewExpendable", "empty tag = latest release");
            doc.SetVersion(0, 0, "1.1.0");
            Check(doc.Entry(0, 0) == "Evaisa-LethalLib-1.1.0", "thunderstore version changed");
            doc.SetVersion(0, 0, " ");
            Check(doc.Entry(0, 0) == "Evaisa-LethalLib", "empty version = latest");
            Throws<FormatException>(() => doc.SetVersion(0, 0, "1.x"), "bad version refused");
            Throws<InvalidOperationException>(() => doc.SetVersion(1, 0, "0.2.0"), "url entries are edited in the file");
            Check(!doc.CanEditEntry(1, 0) && doc.CanEditEntry(0, 0) && doc.CanEditEntry(2, 1), "which entries can be edited");

            // remove: an entry, then the last entry of a source removes the source
            doc.Remove(2, 1);
            Check(doc.Entry(2, 1) == "9-7-8/LC_ModForks@CustomSounds_v81_Fork-v81.1.0", "entry removed");
            Check(doc.Remove(1, 0).Contains("9_7_8-ColliderFix"), "url entry removed");
            Check(doc.Sources.Count == 2 && doc.SourceType(1) == "github", "a source left empty is removed");
            doc.Remove(1, -1);
            Check(doc.Sources.Count == 1, "whole source removed");

            // a document without a thunderstore source: the new one goes after profile codes, before the rest
            var d2 = PackDocument.Parse(@"{""sources"":[{""type"":""thunderstore-code"",""code"":""019e526e-fdb3-54bc-4738-504a7483c583""},{""type"":""github"",""repos"":[""a/b""]}]}");
            d2.AddMod("Evaisa-LethalLib-1.2.0");
            Check(d2.SourceType(0) == "thunderstore-code" && d2.SourceType(1) == "thunderstore" && d2.SourceType(2) == "github", "new thunderstore source after the profile code");
            d2.Description = "added";
            Check(d2.Root.Fields[0].Key == "description" && d2.Root.Fields[1].Key == "sources", "missing description added at the top");
            d2.Name = "N";
            Check(string.Join(",", d2.Root.Fields.Select(f => f.Key)) == "name,description,sources", "missing name added first");
            var d3 = PackDocument.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}]}");
            d3.Description = "";
            Check(!d3.Root.Has("description"), "an empty description isn't added");

            // after edits: still valid for the installer, unknown fields still there, written in the same layout
            var json = doc.ToJson();
            var pack = doc.ToPack();
            Check(pack.Name == "Renamed" && pack.Replaces.Count == 1, "edited pack parses (replaces kept)");
            Check(json.Contains("\"x-notes\": {\n    \"count\": 3,\n    \"ratio\": 1.50,") && json.EndsWith("  \"zz-last\": \"stays last\"\n}\n"), "unknown fields kept as they were");
            var saved = Path.Combine(Scratch, "edited-pack.json");
            Directory.CreateDirectory(Scratch);
            File.WriteAllText(saved, json, new System.Text.UTF8Encoding(false));
            var reloaded = PackDocument.Parse(File.ReadAllText(saved));
            Check(reloaded.ToJson() == json && reloaded.Name == "Renamed", "save, load again: the same");
            Check(!File.ReadAllText(saved).Contains("\r"), "LF line ends");
        }

        /// <summary>Every pack in this repo comes back byte for byte when loaded and saved unchanged.</summary>
        static void RepoPacksRoundTrip()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "packs"))) dir = dir.Parent;
            if (dir == null) { Console.WriteLine("(no packs/ folder found: repo round-trip skipped)"); return; }
            var files = Directory.GetFiles(Path.Combine(dir.FullName, "packs"), "*.json").Concat(Directory.GetFiles(Path.Combine(dir.FullName, "tests"), "*.json")).ToList();
            foreach (var f in files)
            {
                var text = File.ReadAllText(f);
                Check(PackDocument.Parse(text).ToJson() == text, "round-trip unchanged: " + Path.GetFileName(f));
            }
            Check(files.Count >= 2, "repo packs found");
        }
    }
}
