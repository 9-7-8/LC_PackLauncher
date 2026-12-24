using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using PackLauncher.Core;
using static PackLauncher.Tests.Program;

namespace PackLauncher.Tests
{
    /// <summary>url and nexus sources, nxm links, zip layout detection, Lite mode ledger. No real Nexus key is ever used.</summary>
    static class MoreTests
    {
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", name));

        public static void Run()
        {
            SourceParsing();
            NexusApi();
            NxmLinks();
            Detection();
            LiteLedger();
            Replaces();
            VersionMatches();
        }

        /// <summary>The version the app shows (window title, log, User-Agent) is the exe's own &lt;Version&gt; in the csproj
        /// (0.2.1 shipped showing 0.2.0).</summary>
        static void VersionMatches()
        {
            var csproj = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "..", "src", "PackLauncher", "PackLauncher.csproj"));
            if (!File.Exists(csproj)) { Check(false, "csproj found for the version check: " + csproj); return; }
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(csproj), "<Version>([^<]+)</Version>");
            Check(m.Success && AppInfo.Version == m.Groups[1].Value, $"AppInfo.Version {AppInfo.Version} matches the csproj's <Version> {m.Groups[1].Value}");
        }

        static WantedPackage Fake(string key, string version, bool isExplicit, params string[] deps)
        {
            var id = PackageId.Parse(key);
            return new WantedPackage { Info = new VersionInfo { Namespace = id.Namespace, Name = id.Name, Version = version, Dependencies = deps.ToList() }, Explicit = isExplicit, Source = isExplicit ? "test" : "dependency" };
        }

        /// <summary>"replaces": a dependency on an original is satisfied by the pack's fork, so the original isn't installed.</summary>
        static void Replaces()
        {
            var pack = PackParser.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}],
              ""replaces"":{""no00ob-LCSoundTool"":""9_7_8-LCSoundTool_v81_Fork""}}");
            Check(pack.Replaces["NO00OB-lcsoundtool"] == "9_7_8-LCSoundTool_v81_Fork", "replaces parsed, any case");
            Check(pack.DescribeSources().Any(l => l.Contains("Replaces no00ob-LCSoundTool with 9_7_8-LCSoundTool_v81_Fork")), "replaces shown before install");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}],""replaces"":{""A-B-1.0.0"":""C-D""}}"), "replaces with a version");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}],""replaces"":{""A-B"":5}}"), "replaces non-string");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}],""replaces"":[""A-B""]}"), "replaces not an object");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}],""replaces"":{""A-B"":""a-b""}}"), "replaces itself");

            // a sound pack needs the original; the fork is in the pack: no original, and the fork stays
            var res = new Resolution { Pack = pack };
            foreach (var p in new[] { Fake("BepInEx-BepInExPack", "5.4.2305", true), Fake("9_7_8-LCSoundTool_v81_Fork", "81.1.0", true, "BepInEx-BepInExPack-5.4.2100"),
                                      Fake("HoffmanTV-angry_british_bug", "1.0.0", true, "no00ob-LCSoundTool-1.5.1", "BepInEx-BepInExPack-5.4.2100") })
                res.Packages[p.Key] = p;
            var log = new Log();
            Resolver.AddDependencies(res, log);
            Check(!res.Packages.ContainsKey("no00ob-LCSoundTool"), "original not installed when replaced");
            Check(res.Packages.ContainsKey("9_7_8-LCSoundTool_v81_Fork") && res.Packages.Count == 3, "fork kept, nothing else added");
            Check(Resolver.Replacement(res, "no00ob-LCSoundTool") == "9_7_8-LCSoundTool_v81_Fork", "replacement found");
            Check(Resolver.Replacement(res, "Someone-Else") == null, "no replacement for other mods");

            // without the fork in the pack, the replacement doesn't apply (the original would be installed)
            var res2 = new Resolution { Pack = pack };
            res2.Packages["Some-Pack"] = Fake("Some-Pack", "1.0.0", true, "no00ob-LCSoundTool-1.5.1");
            Check(Resolver.Replacement(res2, "no00ob-LCSoundTool") == null, "replacement missing from pack: not used");

            // a dependency kept only through the replacement survives pruning
            var res3 = new Resolution { Pack = pack };
            foreach (var p in new[] { Fake("9_7_8-LCSoundTool_v81_Fork", "81.1.0", false, "Lib-Thing-1.0.0"), Fake("Lib-Thing", "1.0.0", false),
                                      Fake("HoffmanTV-angry_british_bug", "1.0.0", true, "no00ob-LCSoundTool-1.5.1") })
                res3.Packages[p.Key] = p;
            Resolver.AddDependencies(res3, log);
            Check(res3.Packages.ContainsKey("9_7_8-LCSoundTool_v81_Fork") && res3.Packages.ContainsKey("Lib-Thing"), "fork's own dependencies kept through the replacement");

            // other games' loader packs (a hat mod asking for bbepis-BepInExPack and RoR2's packs): always left out,
            // with or without a "replaces" in the pack; the game's BepInEx-BepInExPack stands in
            foreach (var pk in new[] { pack, new Pack() })
            {
                var res4 = new Resolution { Pack = pk };
                foreach (var p in new[] { Fake("BepInEx-BepInExPack", "5.4.2305", false),
                                          Fake("Hats-SomeHats", "1.0.0", true, "bbepis-BepInExPack-5.4.2122", "RiskofThunder-RoR2BepInExPack-1.50.1",
                                               "RiskofThunder-BepInEx_GUI-3.0.3", "RiskofThunder-FixPluginTypesSerialization-1.1.0", "BepInEx-BepInExPack-5.4.2100") })
                    res4.Packages[p.Key] = p;
                Resolver.AddDependencies(res4, log);
                Check(res4.Packages.Count == 2 && res4.Packages.ContainsKey("BepInEx-BepInExPack") && res4.Packages.ContainsKey("Hats-SomeHats"), "loader packs a hat mod names are left out; BepInEx-BepInExPack kept");
                Check(Resolver.Replacement(res4, "BBEPIS-bepinexpack") == "BepInEx-BepInExPack", "bbepis-BepInExPack maps to BepInEx-BepInExPack, any case");
            }
            // the pack's own "replaces" entry for a loader pack wins
            var res5 = new Resolution { Pack = PackParser.Parse(@"{""sources"":[{""type"":""github"",""repos"":[""a/b""]}],""replaces"":{""bbepis-BepInExPack"":""Me-MyLoader""}}") };
            res5.Packages["Me-MyLoader"] = Fake("Me-MyLoader", "1.0.0", true);
            Check(Resolver.Replacement(res5, "bbepis-BepInExPack") == "Me-MyLoader", "the pack's own replaces for a loader pack wins");
        }

        static void SourceParsing()
        {
            var pack = PackParser.Parse(@"{""sources"":[
              {""type"":""url"",""mods"":[{""url"":""https://example.com/files/Thing.zip"",""name"":""Someone-Thing"",""version"":""1.0.0"",""sha256"":""" + new string('a', 64) + @"""},
                                          {""url"":""https://example.com/Plain.dll"",""name"":""Someone-Plain"",""version"":""2""}]},
              {""type"":""nexus"",""mods"":[{""id"":123},{""id"":45,""file"":678}]}]}");
            var url = (UrlSource)pack.Sources[0];
            Check(url.Mods.Count == 2 && url.Mods[0].Id.Key == "Someone-Thing" && url.Mods[0].Sha256 == new string('a', 64) && url.Mods[1].FileName == "Plain.dll", "url source parsed");
            var nx = (NexusSource)pack.Sources[1];
            Check(nx.Mods[0].Id == 123 && nx.Mods[0].File == null && nx.Mods[1].File == 678, "nexus source parsed");
            Check(pack.DescribeSources().Any(d => d.Contains("nexusmods.com/lethalcompany/mods/123")), "nexus described with its page");
            Check(!pack.Sources[0].ThunderstoreOnly && !pack.Sources[1].ThunderstoreOnly, "url/nexus are kept in Lite mode");
            Check(PackParser.Parse(@"{""sources"":[{""type"":""thunderstore"",""mods"":[""A-B""]}]}").Sources[0].ThunderstoreOnly, "thunderstore skipped in Lite mode");

            string U(string mod) => @"{""sources"":[{""type"":""url"",""mods"":[" + mod + "]}]}";
            Throws<FormatException>(() => PackParser.Parse(U(@"{""url"":""http://example.com/a.zip"",""name"":""A-B"",""version"":""1""}")), "url not https");
            Throws<FormatException>(() => PackParser.Parse(U(@"{""url"":""https://example.com/a.exe"",""name"":""A-B"",""version"":""1""}")), "url to an exe");
            Throws<FormatException>(() => PackParser.Parse(U(@"{""url"":""https://example.com/a.7z"",""name"":""A-B"",""version"":""1""}")), "url to a 7z");
            Throws<FormatException>(() => PackParser.Parse(U(@"{""url"":""https://example.com/a.zip"",""version"":""1""}")), "url without name");
            Throws<FormatException>(() => PackParser.Parse(U(@"{""url"":""https://example.com/a.zip"",""name"":""A-B""}")), "url without version");
            Throws<FormatException>(() => PackParser.Parse(U(@"{""url"":""https://example.com/a.zip"",""name"":""A-B"",""version"":""1"",""sha256"":""xyz""}")), "bad sha256");
            Throws<FormatException>(() => PackParser.Parse(U(@"{""url"":""https://example.com:8443/a.zip"",""name"":""A-B"",""version"":""1""}")), "url with a port");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"":[{""type"":""nexus"",""mods"":[{""file"":1}]}]}"), "nexus without id");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"":[{""type"":""nexus"",""mods"":[{""id"":-4}]}]}"), "nexus negative id");
            Throws<FormatException>(() => PackParser.Parse(@"{""sources"":[{""type"":""nexus"",""mods"":[""123""]}]}"), "nexus entry not an object");

            Check(Http.IsAllowed(new Uri("https://supporter-files.nexus-cdn.com/a.zip"), NexusClient.DownloadHosts), "nexus cdn allowed for nexus downloads");
            Check(!Http.IsAllowed(new Uri("https://supporter-files.nexus-cdn.com/a.zip")), "nexus cdn not allowed elsewhere");
            Check(!Http.IsAllowed(new Uri("https://nexus-cdn.com.evil.net/a.zip"), NexusClient.DownloadHosts), "suffix trick refused");
            Check(!Http.IsAllowed(new Uri("https://evilnexus-cdn.com/a.zip"), NexusClient.DownloadHosts), "suffix without dot refused");
            Check(Http.Safe("https://x/y?key=secret") == "https://x/y?...", "query hidden in logs");
        }

        sealed class FakeNexus
        {
            public readonly List<string> Urls = new List<string>();
            public readonly List<IDictionary<string, string>> Headers = new List<IDictionary<string, string>>();
            public bool Premium;
            public HttpStatusCode Status = HttpStatusCode.OK;

            public HttpResult Send(string url, IDictionary<string, string> headers)
            {
                Urls.Add(url); Headers.Add(headers);
                if (Status != HttpStatusCode.OK) return new HttpResult { Status = Status, Body = @"{""message"":""nope""}" };
                string body;
                if (url.EndsWith("/users/validate.json")) body = Fixture("nexus-validate.json").Replace("PREMIUM", Premium ? "true" : "false");
                else if (url.Contains("/download_link.json")) body = Fixture("nexus-download-link.json");
                else if (url.EndsWith("/files.json")) body = Fixture("nexus-files.json");
                else if (url.EndsWith("/mods/123.json")) body = Fixture("nexus-mod.json");
                else body = "{}";
                return new HttpResult { Status = HttpStatusCode.OK, Body = body };
            }
        }

        static void NexusApi()
        {
            var fake = new FakeNexus();
            var c = new NexusClient("test-key-not-real", fake.Send);
            var user = c.Validate();
            Check(user.Name == "tester" && !user.IsPremium, "validate: free account");
            Check(fake.Headers[0]["apikey"] == "test-key-not-real" && fake.Headers[0]["Application-Name"] == AppInfo.FolderName && fake.Headers[0]["Application-Version"] == AppInfo.Version, "nexus headers");
            Check(fake.Urls[0] == "https://api.nexusmods.com/v1/users/validate.json", "validate url");

            var latest = c.PickFile(123, null);
            Check(latest.FileId == 5003 && latest.Version == "1.2.0" && latest.FileName == "BetterThing-123-1-2-0.zip", "latest MAIN file chosen (not the newer OPTIONAL, not the OLD_VERSION)");
            Check(fake.Urls.Last() == "https://api.nexusmods.com/v1/games/lethalcompany/mods/123/files.json", "files url");
            Check(c.PickFile(123, 5001).Version == "1.0.0", "pinned old file");
            Throws<InvalidDataException>(() => c.PickFile(123, 9999), "pinned file missing");
            Throws<InvalidDataException>(() => NexusClient.Choose(Json.Parse(@"{""files"":[{""file_id"":1,""category_name"":""OPTIONAL"",""file_name"":""a.zip""}]}"), 1, null), "no main file");
            Check(c.ModName(123) == "Better Thing", "mod name");

            var link = NxmLink.Parse("nxm://lethalcompany/mods/123/files/5003?key=AbC_12-x&expires=4102444800&user_id=42");
            var uri = c.DownloadUri(123, 5003, link);
            Check(fake.Urls.Last() == "https://api.nexusmods.com/v1/games/lethalcompany/mods/123/files/5003/download_link.json?key=AbC_12-x&expires=4102444800", "free download uses the link's key and expiry");
            Check(uri.StartsWith("https://supporter-files.nexus-cdn.com/"), "download uri");
            c.DownloadUri(123, 5003, null);
            Check(fake.Urls.Last().EndsWith("/download_link.json"), "premium download without key");
            Check(!fake.Urls.Any(u => u.Contains("test-key-not-real")), "API key never in a URL");

            var premium = new FakeNexus { Premium = true };
            Check(new NexusClient("k", premium.Send).IsPremium, "validate: premium");

            foreach (var (status, what) in new[] { (HttpStatusCode.Unauthorized, "401"), ((HttpStatusCode)429, "429"), (HttpStatusCode.Forbidden, "403") })
                Throws<InvalidOperationException>(() => new NexusClient("k", new FakeNexus { Status = status }.Send).Validate(), "nexus " + what);
            Throws<InvalidDataException>(() => new NexusClient("k", new FakeNexus { Status = HttpStatusCode.NotFound }.Send).PickFile(1, null), "nexus 404");
            Throws<NexusKeyMissingException>(() => new NexusClient(null), "no key");
            Throws<InvalidOperationException>(() => new NexusClient("k", (u, h) => new HttpResult { Status = HttpStatusCode.OK, Body = @"[{""URI"":""https://evil.example.com/x.zip""}]" }).DownloadUri(1, 2, null), "download on a foreign host refused");
        }

        static void NxmLinks()
        {
            var l = NxmLink.Parse("nxm://LethalCompany/mods/123/files/456?key=abc&expires=1700000000&user_id=99");
            Check(l.Game == "lethalcompany" && l.ModId == 123 && l.FileId == 456 && l.Key == "abc" && l.Expires == 1700000000 && l.UserId == "99", "nxm parsed");
            Check(l.Expired(new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc)) && !l.Expired(new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc)), "nxm expiry");
            Check(!l.ToString().Contains("abc"), "nxm ToString hides the key");
            Throws<FormatException>(() => NxmLink.Parse("nxm://skyrimspecialedition/mods/1/files/2?key=a&expires=1"), "nxm other game");
            Throws<FormatException>(() => NxmLink.Parse("nxm://lethalcompany/mods/1/files/2?expires=1"), "nxm without key");
            Throws<FormatException>(() => NxmLink.Parse("nxm://lethalcompany/mods/1/files/2?key=a"), "nxm without expiry");
            Throws<FormatException>(() => NxmLink.Parse("nxm://lethalcompany/mods/x/files/2?key=a&expires=1"), "nxm bad mod id");
            Throws<FormatException>(() => NxmLink.Parse("https://lethalcompany/mods/1/files/2?key=a&expires=1"), "not nxm");
            Throws<FormatException>(() => NxmLink.Parse("nxm://lethalcompany/mods/1/files/2?key=a%22%20%26calc&expires=1"), "nxm key with odd characters");
            Check(NxmHandler.CommandFor(@"C:\Apps\PackLauncher.exe") == "\"C:\\Apps\\PackLauncher.exe\" \"%1\"", "nxm handler command");
        }

        static void Detection()
        {
            string D(params string[] rels) => Layout.Detect(rels.ToList(), out _);
            Check(D("manifest.json", "icon.png", "Mod.dll") == "", "thunderstore zip");
            Check(D("BepInEx/plugins/Mod/Mod.dll", "README.txt") == "", "BepInEx folder");
            Check(D("plugins/Mod.dll") == "", "plugins folder");
            Check(D("Mod.dll", "readme.txt") == "", "bare dll");
            Check(D("MyMod v1.2/BepInEx/plugins/Mod.dll", "MyMod v1.2/readme.txt") == "MyMod v1.2/", "wrapped BepInEx folder");
            Check(D("Wrapper/Mod.dll") == "Wrapper/", "wrapped dll");
            Throws<InvalidDataException>(() => D("docs/readme.txt", "art/pic.png"), "unrecognised layout reported");
            Throws<InvalidDataException>(() => D("A/B/Mod.dll"), "dll two folders deep not guessed");
            Throws<InvalidDataException>(() => D("winhttp.dll", "doorstop_config.ini", "BepInEx/core/BepInEx.dll"), "BepInEx bundle refused");

            var root = Path.Combine(Scratch, "detect-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var wrapped = Path.Combine(root, "wrapped.zip");
                using (var z = ZipFile.Open(wrapped, ZipArchiveMode.Create)) { Write(z, "Cool Mod/plugins/Cool.dll", "x"); Write(z, "Cool Mod/config/cool.cfg", "c"); }
                var profile = Path.Combine(root, "p");
                var files = Installer.Install(profile, "Nexus-77", wrapped, false);
                Check(files.SequenceEqual(new[] { "BepInEx/plugins/Nexus-77/Cool.dll" }) && File.Exists(Path.Combine(profile, "BepInEx", "config", "cool.cfg")), "wrapped nexus-style zip installed");
                var dll = Path.Combine(root, "Plain.dll");
                File.WriteAllText(dll, "MZ");
                Check(Installer.Install(profile, "Someone-Plain", dll, false).SequenceEqual(new[] { "BepInEx/plugins/Someone-Plain/Plain.dll" }), "bare dll installed");
            }
            finally { Directory.Delete(root, true); }
        }

        /// <summary>Lite mode against a fake mod manager profile: conflicts are skipped, only our files are removed.</summary>
        static void LiteLedger()
        {
            var root = Path.Combine(Scratch, "lite-" + Guid.NewGuid().ToString("N"));
            var profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(Path.Combine(profile, "BepInEx", "core"));
            File.WriteAllText(Path.Combine(profile, "BepInEx", "core", "BepInEx.Preloader.dll"), "x");
            Directory.CreateDirectory(Path.Combine(profile, "BepInEx", "plugins", "Evaisa-LethalLib"));
            File.WriteAllText(Path.Combine(profile, "BepInEx", "plugins", "Evaisa-LethalLib", "LethalLib.dll"), "theirs");
            Directory.CreateDirectory(Path.Combine(profile, "BepInEx", "plugins", "Other-Taken"));
            File.WriteAllText(Path.Combine(profile, "BepInEx", "plugins", "Other-Taken", "Taken.dll"), "theirs");
            File.WriteAllText(Path.Combine(profile, "mods.yml"), "theirs");
            try
            {
                Check(LiteProfiles.LooksLikeProfile(profile), "fake profile recognised");
                Check(LiteProfiles.Has(profile, "Evaisa-LethalLib") && LiteProfiles.Has(profile, "BepInEx-BepInExPack") && !LiteProfiles.Has(profile, "A-Missing"), "dependency presence");

                var ours = Path.Combine(root, "ours.zip");
                using (var z = ZipFile.Open(ours, ZipArchiveMode.Create)) { Write(z, "manifest.json", "{}"); Write(z, "BepInEx/plugins/Ours/Ours.dll", "ours"); }
                var clash = Path.Combine(root, "clash.zip");
                using (var z = ZipFile.Open(clash, ZipArchiveMode.Create)) { Write(z, "manifest.json", "{}"); Write(z, "Taken.dll", "mine"); }
                var res = new Resolution { Pack = new Pack() };
                res.Packages["Me-Ours"] = new WantedPackage { Info = new VersionInfo { Namespace = "Me", Name = "Ours", Version = "1.0.0" }, Source = "github me/ours", Identity = "x", Explicit = true, TrustedLayout = true, Fetch = () => ours };
                res.Packages["Me-Clash"] = new WantedPackage { Info = new VersionInfo { Namespace = "Me", Name = "Clash", Version = "1.0.0" }, Source = "url", Identity = "y", Explicit = true, Fetch = () => clash };
                var target = new Target { ProfileDir = profile, Lite = true };
                var log = new Log();
                var lines = new List<string>(); log.Line += lines.Add;
                var plan = Installer.MakePlan(res, ProfileState.Load(target.StateFile));
                Installer.Apply(res, plan, target, new PackLocation { Input = "test" }, log);
                var state = ProfileState.Load(target.StateFile);
                Check(File.Exists(Path.Combine(profile, "BepInEx", "packlauncher-installed.json")), "ledger written in the profile");
                Check(state.Packages.Count == 1 && state.Packages[0].Key == "Me-Ours" && state.Packages[0].Hashes.Count == 2, "ledger lists ours with hashes");
                Check(lines.Any(l => l.Contains("Skipped Me-Clash") && l.Contains("same file name")), "same-name plugin skipped with a warning");
                Check(File.ReadAllText(Path.Combine(profile, "mods.yml")) == "theirs", "manager's mods.yml untouched");

                // a profile an older app laid out (before ManagerLayout): its packages are installed again, once
                var st = ProfileState.Load(target.StateFile);
                Check(st.LayoutVersion == ProfileState.CurrentLayout, "ledger records the manager layout");
                Check(!Installer.MakePlan(res, st).Changes.Any(c => c.Key == "Me-Ours"), "current layout: nothing to redo");
                st.LayoutVersion = 0;
                var redo = Installer.MakePlan(res, st).Changes.FirstOrDefault(c => c.Key == "Me-Ours");
                Check(redo != null && redo.Kind == ChangeKind.Update && redo.OldVersion == redo.NewVersion && redo.ToString().Contains("laid out like the mod manager"), "older layout: installed again: " + redo);

                // a file the user changed afterwards is not deleted
                var manifest = Path.Combine(profile, "BepInEx", "plugins", "Me-Ours", "manifest.json");
                File.WriteAllText(manifest, "edited");
                int n = Installer.RemoveAll(target, log);
                Check(n == 1 && !File.Exists(Path.Combine(profile, "BepInEx", "plugins", "Me-Ours", "Ours", "Ours.dll")), "remove: our dll gone");
                Check(File.Exists(manifest), "remove: changed file left");
                Check(File.Exists(Path.Combine(profile, "BepInEx", "plugins", "Evaisa-LethalLib", "LethalLib.dll")) && File.Exists(Path.Combine(profile, "BepInEx", "plugins", "Other-Taken", "Taken.dll")), "remove: their files stay");
                Check(!File.Exists(target.StateFile), "remove: ledger gone");

                // the manager already has the same Author-Name folder: skipped
                res.Packages.Remove("Me-Clash");
                Directory.CreateDirectory(Path.Combine(profile, "BepInEx", "plugins", "Me-Ours", "Ours"));
                File.WriteAllText(Path.Combine(profile, "BepInEx", "plugins", "Me-Ours", "Ours", "Ours.dll"), "theirs now");
                lines.Clear();
                Installer.Apply(res, Installer.MakePlan(res, ProfileState.Load(target.StateFile)), target, new PackLocation { Input = "test" }, log);
                Check(lines.Any(l => l.Contains("already has BepInEx/plugins/Me-Ours")) && File.ReadAllText(Path.Combine(profile, "BepInEx", "plugins", "Me-Ours", "Ours", "Ours.dll")) == "theirs now", "manager's folder not overwritten");
            }
            finally { Directory.Delete(root, true); }
        }

        // ---- commands: a real Lite run against a test profile ----

        public static int Lite(string pack, string profile)
        {
            var log = new Log(); log.Line += Console.WriteLine;
            var s = new Session(log);
            s.Check(pack, profile);
            Console.WriteLine("---- confirmation text ----\n" + s.ConfirmText() + "\n---------------------------");
            if (!s.Plan.UpToDate) s.Apply();
            var again = new Session(log); again.Check(pack, profile);
            Console.WriteLine(again.Plan.UpToDate ? "SECOND CHECK: up to date" : "SECOND CHECK: NOT up to date");
            return 0;
        }

        public static int LiteRemove(string profile)
        {
            var log = new Log(); log.Line += Console.WriteLine;
            Console.WriteLine("removed " + Installer.RemoveAll(new Target { ProfileDir = Path.GetFullPath(profile), Lite = true }, log));
            return 0;
        }
    }
}
