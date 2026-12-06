using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PackLauncher.Core;

namespace PackLauncher.Tests
{
    static class Program
    {
        static int failed, passed;
        // test files go next to the test tool (never in %TEMP%)
        internal static readonly string Scratch = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "unit-scratch");

        static int Main(string[] args)
        {
            var cmd = args.Length > 0 ? args[0] : "unit";
            try
            {
                switch (cmd)
                {
                    case "unit": return Unit();
                    case "install": return Install(args[1]);
                    case "check": return CheckPack(args.Skip(1).ToArray());
                    case "tree": return Tree(args[1]);
                    case "code": return Code(args[1]);
                    case "play": return Play(args[1]);
                    case "lite": return MoreTests.Lite(args[1], args[2]);
                    case "lite-remove": return MoreTests.LiteRemove(args[1]);
                    default: Console.WriteLine("usage: unit | install <pack> | check <pack>... | tree <pack> | code <profile code> | play <pack>"); return 2;
                }
            }
            catch (Exception e) { Console.WriteLine("FAILED: " + e); return 1; }
        }

        static Log ConsoleLog()
        {
            var log = new Log();
            log.Line += Console.WriteLine;
            return log;
        }

        // ---- commands that drive the real code -------------------------------------------------

        static int Install(string pack)
        {
            var s = new Session(ConsoleLog());
            s.Check(pack);
            Console.WriteLine("---- confirmation text ----\n" + s.ConfirmText() + "\n---------------------------");
            if (!s.Plan.UpToDate) s.Apply();
            // a second check must find nothing to do
            var again = new Session(ConsoleLog());
            again.Check(pack);
            Console.WriteLine(again.Plan.UpToDate ? "SECOND CHECK: up to date" : "SECOND CHECK: NOT up to date");
            Console.WriteLine("PROFILE " + s.ProfileDir);
            return again.Plan.UpToDate ? 0 : 1;
        }

        /// <summary>
        /// Dry run: reads each pack and resolves every mod to an exact version with the app's own parser and resolver
        /// (the same Session.Check the window runs), without installing. Downloads only go to the cache.
        /// Prints one line per package: key, version, where it comes from.
        /// </summary>
        static int CheckPack(string[] packs)
        {
            int bad = 0;
            foreach (var pack in packs)
            {
                Console.WriteLine("==== " + pack);
                try
                {
                    var log = new Log();
                    log.Line += l => { if (l.Contains("WARNING: ") || l.Contains("ERROR: ")) Console.WriteLine("  " + l); };
                    var s = new Session(log);
                    s.Check(pack);
                    foreach (var p in s.Resolution.Packages.Values.OrderBy(p => p.Explicit ? 0 : 1).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                        Console.WriteLine($"  {p.Key} {p.Version}  [{(p.Explicit ? p.Source : "dependency")}]");
                    Console.WriteLine($"  OK: {s.Resolution.Packages.Count} packages");
                }
                catch (Exception e) { bad++; Console.WriteLine("  FAILED: " + e.Message); }
            }
            return bad == 0 ? 0 : 1;
        }

        /// <summary>The pack view's tree as text (the same PackTree.Load the window runs; installs nothing).</summary>
        static int Tree(string pack)
        {
            var log = new Log();
            log.Line += l => { if (l.Contains("WARNING: ") || l.Contains("ERROR: ")) Console.Error.WriteLine(l); };
            var doc = PackDocument.Parse(Session.ReadPackJson(PackLocation.Parse(pack), log));
            var nodes = PackTree.Load(doc, log, () => new NexusClient(NexusKeyStore.Load()));
            Console.Write(PackTree.ToText(nodes));
            return nodes.Any(n => n.Kind == TreeKind.Error) ? 1 : 0;
        }

        static int Code(string code)
        {
            var zip = Thunderstore.ProfileCodeZip(code);
            var mods = Thunderstore.ReadExport(zip, out var name);
            Console.WriteLine($"profile \"{name}\": {mods.Count} mods ({mods.Count(m => !m.Enabled)} turned off), zip {new FileInfo(zip).Length} bytes");
            foreach (var m in mods.Take(8)) Console.WriteLine($"  {m.Key} {m.Version}{(m.Enabled ? "" : " (off)")}");
            using (var z = ZipFile.OpenRead(zip))
            {
                ZipSafety.CheckAll(z);
                Console.WriteLine($"  {z.Entries.Count(e => Installer.MapCodeFile(ZipSafety.SafeRelative(e.FullName) ?? "") != null)} settings files would be applied");
            }
            return mods.Count > 0 ? 0 : 1;
        }

        /// <summary>Launches through the same code as the Play button and prints the new game's PID.</summary>
        static int Play(string pack)
        {
            var before = new HashSet<int>(Process.GetProcessesByName(Launcher.GameProcessName).Select(p => p.Id));
            if (before.Count > 0) { Console.WriteLine("Lethal Company is already running: not starting."); return 3; }
            var loc = PackLocation.Parse(pack);
            var log = ConsoleLog();
            log.SetFile(Session.ProfileDirFor(loc) + ".log");
            Launcher.Launch(Session.ProfileDirFor(loc), log);
            for (int i = 0; i < 90; i++)
            {
                var now = Process.GetProcessesByName(Launcher.GameProcessName).Where(p => !before.Contains(p.Id)).ToList();
                if (now.Count > 0) { Console.WriteLine("GAME PID " + now[0].Id); return 0; }
                System.Threading.Thread.Sleep(2000);
            }
            Console.WriteLine("The game did not start within 3 minutes.");
            return 1;
        }

        // ---- unit tests ------------------------------------------------------------------------

        internal static void Check(bool ok, string what)
        {
            if (ok) passed++; else { failed++; Console.WriteLine("FAIL: " + what); }
        }

        internal static void Throws<T>(Action a, string what) where T : Exception
        {
            try { a(); failed++; Console.WriteLine("FAIL (no exception): " + what); }
            catch (T) { passed++; }
            catch (Exception e) { failed++; Console.WriteLine($"FAIL (wrong exception {e.GetType().Name}: {e.Message}): {what}"); }
        }

        static int Unit()
        {
            PackTests();
            LocationTests();
            YamlTests();
            ZipTests();
            LayoutTests();
            MoreTests.Run();
            PackEditorTests.Run();
            Console.WriteLine($"{passed} passed, {failed} failed");
            return failed == 0 ? 0 : 1;
        }

        static void PackTests()
        {
            var pack = PackParser.Parse(@"{
              ""name"": ""Friends Pack"",
              ""sources"": [
                {""type"": ""thunderstore-code"", ""code"": ""019e526e-fdb3-54bc-4738-504a7483c583""},
                {""type"": ""thunderstore"", ""mods"": [""Evaisa-LethalLib-1.2.0"", ""notnotnotswipez-MoreCompany""]},
                {""type"": ""github"", ""repos"": [""9-7-8/LC_ColliderFix"", ""9-7-8/LC_CrewExpendable@v0.1.2""]}
              ]}");
            Check(pack.Name == "Friends Pack", "pack name");
            Check(pack.Sources.Count == 3, "three sources");
            Check(((ThunderstoreCodeSource)pack.Sources[0]).Code == "019e526e-fdb3-54bc-4738-504a7483c583", "code");
            var ts = (ThunderstoreSource)pack.Sources[1];
            Check(ts.Mods[0].Key == "Evaisa-LethalLib" && ts.Mods[0].Version == "1.2.0", "pinned mod");
            Check(ts.Mods[1].Version == null && ts.Mods[1].Name == "MoreCompany", "latest mod");
            var gs = (GitHubSource)pack.Sources[2];
            Check(gs.Repos[0].Slug == "9-7-8/LC_ColliderFix" && gs.Repos[0].Tag == null, "github latest");
            Check(gs.Repos[1].Tag == "v0.1.2", "github pinned");
            Check(pack.DescribeSources().Count == 5, "every source described");
            Check(pack.SourcesFingerprint() != PackParser.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}]}").SourcesFingerprint(), "fingerprint differs");

            Throws<FormatException>(() => PackParser.Parse("not json"), "bad json");
            Throws<FormatException>(() => PackParser.Parse("[]"), "array root");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": []}"), "empty sources");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""url"",""url"":""x""}]}"), "unknown type");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""mods"":[""a-b""]}]}"), "missing type");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""thunderstore"",""mods"":[""JustOneWord""]}]}"), "bad mod id");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""thunderstore"",""mods"":[""A-B-1.2""]}]}"), "bad version");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""thunderstore"",""mods"":[]}]}"), "empty mods");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""thunderstore"",""mods"":[5]}]}"), "non-string mod");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""github"",""repos"":[""noslash""]}]}"), "bad repo");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""github"",""repos"":[""a/b/c""]}]}"), "repo with path");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""github"",""repos"":[""../b""]}]}"), "repo dotdot");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""github"",""repos"":[""a/b@""]}]}"), "empty tag");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"": [{""type"":""thunderstore-code"",""code"":""../../x""}]}"), "bad code");

            Check(Versions.Compare("1.10.0", "1.9.3") > 0, "version compare numeric");
            Check(Versions.Compare("5.4.2305", "5.4.2100") > 0, "bepinex versions");
            Check(Versions.Compare("1.0.0", "1.0.0") == 0, "version equal");
        }

        static void LocationTests()
        {
            var a = PackLocation.Parse("9-7-8/LC_FriendsPack");
            Check(a.Url == "https://raw.githubusercontent.com/9-7-8/LC_FriendsPack/HEAD/pack.json", "short name url: " + a.Url);
            Check(a.Slug == "9-7-8_LC_FriendsPack", "short name slug: " + a.Slug);
            var b = PackLocation.Parse("9-7-8/LC_FriendsPack/packs/weekend.json");
            Check(b.Url.EndsWith("/HEAD/packs/weekend.json"), "short name with path");
            var b2 = PackLocation.Parse("9-7-8/LC_PackLauncher/packs/test-crew");
            Check(b2.Url == "https://raw.githubusercontent.com/9-7-8/LC_PackLauncher/HEAD/packs/test-crew.json", "short name with path, no .json: " + b2.Url);
            Check(b2.Slug == "9-7-8_LC_PackLauncher_test-crew", "path slug: " + b2.Slug);
            Check(PackLocation.Parse("9-7-8/LC_PackLauncher/packs/test-crew.json").Slug == b2.Slug, "same slug with or without .json");
            Check(PackLocation.Parse("a/b/friends.v2").Url.EndsWith("/HEAD/friends.v2.json"), "dotted name gets .json");
            Check(PackLocation.Parse("a/b/Pack.JSON").Url.EndsWith("/HEAD/Pack.JSON"), ".json in any case kept");
            Throws<FormatException>(() => PackLocation.Parse("a/b/packs/../x"), "dotdot in path");
            var c = PackLocation.Parse("https://raw.githubusercontent.com/9-7-8/LC_FriendsPack/main/pack.json");
            Check(c.Url.EndsWith("/main/pack.json") && c.Slug.StartsWith("9-7-8_LC_FriendsPack-"), "url slug: " + c.Slug);
            Throws<FormatException>(() => PackLocation.Parse("https://example.com/my/pack.json"), "url on another host");
            Throws<FormatException>(() => PackLocation.Parse("http://raw.githubusercontent.com/a/b/main/pack.json"), "plain http url");
            Check(Http.IsAllowed(new Uri("https://gcdn.thunderstore.io/x.zip")) && !Http.IsAllowed(new Uri("https://thunderstore.io.evil.com/x")), "host list");
            Throws<FormatException>(() => PackLocation.Parse(""), "empty input");
            Throws<FormatException>(() => PackLocation.Parse("a/../b"), "dotdot short name");
            Throws<FormatException>(() => PackLocation.Parse("just some words"), "nonsense input");
            Directory.CreateDirectory(Scratch);
            var tmp = Path.Combine(Scratch, "pl-test-pack.json");
            File.WriteAllText(tmp, "{}");
            var d = PackLocation.Parse(tmp);
            Check(d.LocalPath == Path.GetFullPath(tmp) && d.Url == null && d.Slug.StartsWith("local_pl-test-pack-"), "local file");
            File.Delete(tmp);
        }

        static void YamlTests()
        {
            var export = @"profileName: 2025.05.22.01
mods:
  - name: BepInEx-BepInExPack
    version:
      major: 5
      minor: 4
      patch: 2305
    enabled: true
  - name: notnotnotswipez-MoreCompany
    version:
      major: 1
      minor: 14
      patch: 0
    enabled: false
";
            var mods = Thunderstore.ParseExport(export, out var name);
            Check(name == "2025.05.22.01", "profile name");
            Check(mods.Count == 2 && mods[0].Key == "BepInEx-BepInExPack" && mods[0].Version == "5.4.2305" && mods[0].Enabled, "first mod");
            Check(mods[1].Version == "1.14.0" && !mods[1].Enabled, "disabled mod");
            Check(Thunderstore.ParseExport("profileName: x\r\nmods: []\r\n", out _).Count == 0, "no mods, CRLF");

            var y = (Dictionary<string, object>)MiniYaml.Parse(@"# comment
- manifestVersion: 1
  name: ""Author-Mod""  # trailing comment
  description: ""a \""quoted\"" # not a comment\nline""
  single: 'it''s'
  dependencies:
    - ""A-B-1.0.0""
    - C-D-2.0.0
  empty: []
  nothing:
  versionNumber:
    major: 1
- name: second
".Replace("- manifestVersion", "list:\n- manifestVersion"));
            var list = (List<object>)y["list"];
            var first = (Dictionary<string, object>)list[0];
            Check(list.Count == 2, "yaml list count");
            Check((string)first["name"] == "Author-Mod", "yaml quoted value");
            Check((string)first["description"] == "a \"quoted\" # not a comment\nline", "yaml escapes: " + first["description"]);
            Check((string)first["single"] == "it's", "yaml single quotes");
            Check(((List<object>)first["dependencies"]).Count == 2 && (string)((List<object>)first["dependencies"])[1] == "C-D-2.0.0", "yaml nested list");
            Check(((List<object>)first["empty"]).Count == 0, "yaml empty list");
            Check(first["nothing"] == null, "yaml null");
            Check((string)((Dictionary<string, object>)first["versionNumber"])["major"] == "1", "yaml nested map");
            Check((string)((Dictionary<string, object>)list[1])["name"] == "second", "yaml second item");
            var top = (List<object>)MiniYaml.Parse("- a\n- b\n");
            Check(top.Count == 2 && (string)top[1] == "b", "yaml scalar list");
            Throws<FormatException>(() => MiniYaml.Parse("a: 1\n   b: 2\n"), "yaml bad indent");
            Throws<FormatException>(() => MiniYaml.Parse("a: {x: 1}\n"), "yaml flow map");
            Throws<FormatException>(() => MiniYaml.Parse("just text\n"), "yaml no key");
            Check((string)((Dictionary<string, object>)MiniYaml.Parse("a: \"\\x41\\U0001F600\"\n"))["a"] == "A\U0001F600", "yaml \\x and \\U escapes (as the mod manager writes them)");
            Throws<FormatException>(() => MiniYaml.Parse("a: \"\\xZZ\"\n"), "yaml bad \\x escape");
            Throws<InvalidDataException>(() => Thunderstore.ParseExport("mods:\n  - name: Bad\n", out _), "export bad name");
            Throws<InvalidDataException>(() => Thunderstore.ParseExport("mods:\n  - name: A-B\n    version:\n      major: 1\n", out _), "export missing minor");

            var code = Thunderstore.DecodeProfileCode("#r2modman\n" + Convert.ToBase64String(Encoding.ASCII.GetBytes("PK-test")));
            Check(Encoding.ASCII.GetString(code) == "PK-test", "profile code decode");
            Throws<InvalidDataException>(() => Thunderstore.DecodeProfileCode("<html>"), "profile code without header");
            Throws<InvalidDataException>(() => Thunderstore.DecodeProfileCode("#r2modman\n!!!"), "profile code bad base64");
        }

        static void ZipTests()
        {
            Check(ZipSafety.SafeRelative("BepInEx/plugins/a.dll") == "BepInEx/plugins/a.dll", "safe path");
            Check(ZipSafety.SafeRelative("config\\a.cfg") == "config/a.cfg", "backslash path");
            Check(ZipSafety.SafeRelative("a/./b//c") == "a/b/c", "dot and double slash");
            Check(ZipSafety.SafeRelative("folder/") == null, "directory entry");
            foreach (var bad in new[] { "../x", "a/../../x", "a\\..\\..\\x", "/abs/x", "\\abs\\x", "C:/x", "C:x", "a/b:stream", "a/ ../x", "a/../x", "a/<x>", "a/... /x" })
                Throws<InvalidDataException>(() => ZipSafety.SafeRelative(bad), "unsafe path " + bad);

            var root = Path.Combine(Scratch, "zip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Check(ZipSafety.Inside(root, "a/b.txt").StartsWith(root), "inside ok");
                Throws<InvalidDataException>(() => ZipSafety.Inside(root, "../x"), "inside escape");
                Throws<InvalidDataException>(() => ZipSafety.Inside(Path.Combine(root, "pro"), "../profile2/x"), "inside sibling with shared prefix");

                // a zip holding a program: the program is not written, the rest is
                var withExe = Path.Combine(root, "withexe.zip");
                using (var z = ZipFile.Open(withExe, ZipArchiveMode.Create)) { Write(z, "B.dll", "x"); Write(z, "tools/setup.exe", "MZ"); }
                var p2 = Path.Combine(root, "profile2");
                var f2 = Installer.InstallZip(p2, "A-B", withExe);
                Check(f2.Count == 1 && !File.Exists(Path.Combine(p2, "BepInEx", "plugins", "A-B", "tools", "setup.exe")), "exe in zip not written");

                // an evil zip: nothing at all may be written, not even its good files
                var evil = Path.Combine(root, "evil.zip");
                using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
                {
                    Write(z, "BepInEx/plugins/good.dll", "x");
                    Write(z, "../../escaped.txt", "x");
                }
                var profile = Path.Combine(root, "profile");
                Throws<InvalidDataException>(() => Installer.InstallZip(profile, "A-B", evil), "evil zip refused");
                Check(!Directory.Exists(profile) && !File.Exists(Path.Combine(root, "..", "escaped.txt")), "evil zip wrote nothing");
                Throws<InvalidDataException>(() => ZipSafety.ExtractTo(evil, Path.Combine(root, "x")), "evil zip extract refused");

                // a good mod zip installs in the r2modman layout, and does not overwrite an existing config
                var good = Path.Combine(root, "good.zip");
                using (var z = ZipFile.Open(good, ZipArchiveMode.Create))
                {
                    Write(z, "manifest.json", "{}");
                    Write(z, "BepInEx/plugins/Mod/Mod.dll", "dll");
                    Write(z, "BepInEx/config/mod.cfg", "default");
                }
                Directory.CreateDirectory(Path.Combine(profile, "BepInEx", "config"));
                File.WriteAllText(Path.Combine(profile, "BepInEx", "config", "mod.cfg"), "mine");
                var files = Installer.InstallZip(profile, "A-Mod", good);
                Check(File.Exists(Path.Combine(profile, "BepInEx", "plugins", "A-Mod", "Mod", "Mod.dll")), "plugin placed");
                Check(File.Exists(Path.Combine(profile, "BepInEx", "plugins", "A-Mod", "manifest.json")), "manifest placed");
                Check(File.ReadAllText(Path.Combine(profile, "BepInEx", "config", "mod.cfg")) == "mine", "config kept");
                Check(files.Count == 2 && !files.Any(Layout.IsConfig), "files tracked without configs");
            }
            finally { Directory.Delete(root, true); }
        }

        internal static void Write(ZipArchive z, string name, string text)
        {
            using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(text);
        }

        static void LayoutTests()
        {
            // Exactly Thunderstore Mod Manager / r2modman's layout (ManagerLayout; proven file for file against a manager-made profile)
            string At(string key, params string[] entries) => string.Join(" | ", ManagerLayout.Plan(key, entries).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key));
            Check(At("9_7_8-ColliderFix", "BepInEx/plugins/ColliderFix/ColliderFix.dll") == "BepInEx/plugins/9_7_8-ColliderFix/ColliderFix/ColliderFix.dll", "plugins folder copied with its subfolders");
            Check(At("A-B", "icon.png") == "BepInEx/plugins/A-B/icon.png", "root file");
            Check(At("A-B", "plugins/B.dll") == "BepInEx/plugins/A-B/B.dll", "root plugins folder");
            Check(At("A-B", "patchers/P.dll") == "BepInEx/patchers/A-B/P.dll" && At("A-B", "BepInEx/patchers/P.dll") == "BepInEx/patchers/A-B/P.dll", "patchers");
            Check(At("A-B", "BepInEx/config/b.cfg") == "BepInEx/config/b.cfg" && At("A-B", "config/b.cfg") == "BepInEx/config/b.cfg", "config");
            Check(At("qwbarch-MirageCore", "FSharp.Core/FSharp.Core.dll", "manifest.json") == "BepInEx/plugins/qwbarch-MirageCore/FSharp.Core.dll | BepInEx/plugins/qwbarch-MirageCore/manifest.json",
                "a folder that isn't a BepInEx folder is flattened, as the manager does (the old layout kept it and Mirage hung)");
            Check(At("A-B", "Assets/thing.bundle") == "BepInEx/plugins/A-B/thing.bundle", "other folder flattened");
            Check(At("A-B", "X.mm.dll") == "BepInEx/monomod/A-B/X.mm.dll", "monomod by extension");
            Check(At("BepInEx-BepInExPack", "BepInExPack/winhttp.dll", "BepInExPack/BepInEx/core/BepInEx.Preloader.dll", "BepInExPack/manifest.json", "icon.png")
                == "BepInEx/core/BepInEx.Preloader.dll | winhttp.dll", "BepInExPack: loader at the profile root, no manifest or icon");
            Check(Installer.MapCodeFile("config/a.cfg") == "BepInEx/config/a.cfg", "code config");
            Check(Installer.MapCodeFile("BepInEx/plugins/x753-More_Suits/moresuits/a.json") == "BepInEx/plugins/x753-More_Suits/moresuits/a.json", "code BepInEx file");
            Check(Installer.MapCodeFile("winhttp.dll") == null, "code root file skipped");
            Check(GitHub.NamespaceFor("9-7-8") == "9_7_8", "github namespace");
            GitHubReleaseTests();
        }

        static void GitHubReleaseTests()
        {
            var log = new Log();
            var forks = GitHubSource.ParseRepo("9-7-8/LC_ModForks@LCSoundTool_v81_Fork-v81.1.0");
            Check(forks.Slug == "9-7-8/LC_ModForks" && forks.Tag == "LCSoundTool_v81_Fork-v81.1.0", "fork tag form");
            // one release (latest or a tag)
            var one = GitHub.ParseRelease(forks, @"{""tag_name"":""LCSoundTool_v81_Fork-v81.1.0"",""assets"":[{""name"":""LCSoundTool_v81_Fork-81.1.0.zip"",""browser_download_url"":""https://github.com/x/y/releases/download/t/LCSoundTool_v81_Fork-81.1.0.zip""}]}", log);
            Check(one.Tag == "LCSoundTool_v81_Fork-v81.1.0" && one.AssetName == "LCSoundTool_v81_Fork-81.1.0.zip", "tagged release asset");
            // a list of releases (repo with only pre-releases): the newest that isn't a draft
            var list = GitHub.ParseRelease(GitHubSource.ParseRepo("a/b"), @"[
                {""tag_name"":""v0.3.0"",""draft"":true,""prerelease"":true,""assets"":[{""name"":""B-0.3.0.zip"",""browser_download_url"":""u3""}]},
                {""tag_name"":""v0.2.0"",""draft"":false,""prerelease"":true,""assets"":[{""name"":""B-0.2.0.zip"",""browser_download_url"":""u2""}]},
                {""tag_name"":""v0.1.0"",""draft"":false,""prerelease"":true,""assets"":[{""name"":""B-0.1.0.zip"",""browser_download_url"":""u1""}]}]", log);
            Check(list.Tag == "v0.2.0" && list.AssetUrl == "u2", "newest non-draft pre-release: " + list.Tag);
            Throws<InvalidDataException>(() => GitHub.ParseRelease(GitHubSource.ParseRepo("a/b"), "[]", log), "no releases at all");
            Throws<InvalidDataException>(() => GitHub.ParseRelease(GitHubSource.ParseRepo("a/b"), @"{""tag_name"":""v1"",""assets"":[]}", log), "release without zip");
            Check(Layout.IsBlocked("BepInEx/plugins/A-B/setup.EXE") && Layout.IsBlocked("BepInEx/plugins/A-B/run.ps1") && !Layout.IsBlocked("BepInEx/plugins/A-B/B.dll"), "programs and scripts blocked");
        }
    }
}
