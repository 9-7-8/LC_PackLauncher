using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PackLauncher.Core
{
    public sealed class InstalledPackage
    {
        public string Key { get; set; }
        public string Version { get; set; }
        public string Source { get; set; }
        public string Identity { get; set; }
        public string Description { get; set; }
        public string WebsiteUrl { get; set; }
        public List<string> Dependencies { get; set; } = new List<string>();
        /// <summary>Profile-relative files this package put there (config files excluded: those are never deleted).</summary>
        public List<string> Files { get; set; } = new List<string>();
        /// <summary>SHA-256 of each file when it was written; a file that changed since is left alone.</summary>
        public Dictionary<string, string> Hashes { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// What the app installed in a profile. Full mode: &lt;profile&gt;\packlauncher-state.json in the app's own profile.
    /// Lite mode: &lt;profile&gt;\BepInEx\packlauncher-installed.json in the user's mod manager profile (the ledger).
    /// </summary>
    public sealed class ProfileState
    {
        public string PackInput { get; set; }
        public string PackName { get; set; }
        public string ApprovedSources { get; set; }
        public List<string> AppliedCodes { get; set; } = new List<string>();
        public List<InstalledPackage> Packages { get; set; } = new List<InstalledPackage>();
        /// <summary>
        /// 2 = packages laid out exactly like Thunderstore Mod Manager / r2modman (ManagerLayout, since 0.2.1). 0 = an older
        /// app's layout (it kept folders the manager flattens, which broke Mirage): those packages are installed again.
        /// </summary>
        public int LayoutVersion { get; set; }
        public const int CurrentLayout = 2;

        public static string PathFor(string profileDir, bool lite) =>
            lite ? Path.Combine(profileDir, "BepInEx", "packlauncher-installed.json") : Path.Combine(profileDir, "packlauncher-state.json");

        public static ProfileState Load(string file)
        {
            if (!File.Exists(file)) return new ProfileState();
            return Json.Deserialize<ProfileState>(File.ReadAllText(file)) ?? new ProfileState();
        }

        public void Save(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file + ".tmp", Json.Serialize(this));
            if (File.Exists(file)) File.Delete(file);
            File.Move(file + ".tmp", file);
        }
    }

    public enum ChangeKind { Add, Update, Remove, Settings }

    public sealed class Change
    {
        public ChangeKind Kind;
        public string Key, OldVersion, NewVersion, Source;
        public override string ToString()
        {
            switch (Kind)
            {
                case ChangeKind.Add: return $"+ add     {Key} {NewVersion}  ({Source})";
                case ChangeKind.Update: return OldVersion == NewVersion
                    ? $"~ again   {Key} {NewVersion}  (laid out like the mod manager does)"
                    : $"~ update  {Key} {OldVersion} -> {NewVersion}  ({Source})";
                case ChangeKind.Remove: return $"- remove  {Key} {OldVersion}";
                default: return $"* settings from profile code {Key} (overwrites those config files)";
            }
        }
    }

    public sealed class Plan
    {
        public List<Change> Changes = new List<Change>();
        public bool SourcesNeedApproval;
        public bool UpToDate => Changes.Count == 0 && !SourcesNeedApproval;
    }

    /// <summary>Where installs go: the app's own profile (Full) or a mod manager's profile (Lite).</summary>
    public sealed class Target
    {
        public string ProfileDir;
        public bool Lite;
        public string StateFile => ProfileState.PathFor(ProfileDir, Lite);
    }

    public static class Installer
    {
        public static Plan MakePlan(Resolution res, ProfileState state)
        {
            var plan = new Plan { SourcesNeedApproval = state.ApprovedSources != res.Pack.SourcesFingerprint() };
            var have = state.Packages.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var w in res.Packages.Values.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!have.TryGetValue(w.Key, out var h)) plan.Changes.Add(new Change { Kind = ChangeKind.Add, Key = w.Key, NewVersion = w.Version, Source = w.Source });
                else if (h.Version != w.Version || (h.Identity ?? "") != (w.Identity ?? "") || state.LayoutVersion < ProfileState.CurrentLayout)
                    plan.Changes.Add(new Change { Kind = ChangeKind.Update, Key = w.Key, OldVersion = h.Version, NewVersion = w.Version, Source = w.Source });
            }
            foreach (var h in state.Packages.Where(h => !res.Packages.ContainsKey(h.Key)).OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
                plan.Changes.Add(new Change { Kind = ChangeKind.Remove, Key = h.Key, OldVersion = h.Version });
            foreach (var c in res.ProfileCodes.Where(c => !state.AppliedCodes.Contains(c.Code)))
                plan.Changes.Add(new Change { Kind = ChangeKind.Settings, Key = c.Code });
            return plan;
        }

        /// <summary>Downloads what changed (in parallel), then installs it one package at a time, saving state after each.</summary>
        public static void Apply(Resolution res, Plan plan, Target target, PackLocation loc, Log log)
        {
            var profileDir = target.ProfileDir;
            Directory.CreateDirectory(profileDir);
            var state = ProfileState.Load(target.StateFile);
            state.PackInput = loc.Input;
            state.PackName = res.Pack.Name;
            state.ApprovedSources = res.Pack.SourcesFingerprint();
            state.Save(target.StateFile);

            var toInstall = plan.Changes.Where(c => c.Kind == ChangeKind.Add || c.Kind == ChangeKind.Update).Select(c => res.Packages[c.Key]).ToList();
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            if (toInstall.Count > 0) log.Info($"Getting {toInstall.Count} packages (downloaded only if not in the cache yet)...");
            Parallel.ForEach(toInstall, new ParallelOptions { MaxDegreeOfParallelism = 4 }, p =>
            {
                try { var f = p.Fetch(); lock (files) files[p.Key] = f; }
                catch (Exception e) { lock (errors) errors.Add($"{p.Info.FullName}: {e.Message}"); }
            });
            if (errors.Count > 0) throw new IOException("Some downloads failed, nothing was changed:\n" + string.Join("\n", errors));

            foreach (var c in plan.Changes.Where(c => c.Kind == ChangeKind.Remove))
            {
                var h = state.Packages.First(p => p.Key.Equals(c.Key, StringComparison.OrdinalIgnoreCase));
                DeleteFiles(profileDir, h, log);
                state.Packages.Remove(h);
                state.Save(target.StateFile);
                log.Info($"Removed {c.Key} {c.OldVersion}");
            }

            foreach (var p in toInstall.OrderBy(p => p.Key == Layout.BepInExPackKey ? 0 : 1).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var old = state.Packages.FirstOrDefault(h => h.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase));
                var ours = new HashSet<string>(state.Packages.SelectMany(x => x.Files), StringComparer.OrdinalIgnoreCase);
                if (target.Lite)
                {
                    var conflict = LiteConflict(profileDir, p, files[p.Key], ours);
                    if (conflict != null) { log.Warn($"Skipped {p.Info.FullName}: {conflict}"); continue; }
                }
                if (old != null) { DeleteFiles(profileDir, old, log); state.Packages.Remove(old); }
                var written = Install(profileDir, p.Key, files[p.Key], p.TrustedLayout, log);
                state.Packages.Add(new InstalledPackage
                {
                    Key = p.Key, Version = p.Version, Source = p.Source, Identity = p.Identity, Description = p.Info.Description,
                    WebsiteUrl = p.Info.WebsiteUrl, Dependencies = p.Info.Dependencies.ToList(), Files = written,
                    Hashes = written.ToDictionary(f => f, f => Hashing.Sha256File(ZipSafety.Inside(profileDir, f)), StringComparer.OrdinalIgnoreCase),
                });
                state.Save(target.StateFile);
                log.Info($"Installed {p.Info.FullName} ({p.Source})");
            }

            foreach (var c in plan.Changes.Where(c => c.Kind == ChangeKind.Settings))
            {
                var zip = res.ProfileCodes.First(x => x.Code == c.Key).ZipPath;
                int count = ApplyProfileCodeFiles(profileDir, zip, log);
                state.AppliedCodes.Add(c.Key);
                state.Save(target.StateFile);
                log.Info($"Applied {count} settings files from profile code {c.Key}");
            }

            state.LayoutVersion = ProfileState.CurrentLayout;
            state.Save(target.StateFile);
            if (!target.Lite) WriteModsYml(profileDir, state);
            log.Info("Profile is up to date.");
        }

        /// <summary>
        /// Lite mode: never overwrite what the user's mod manager put there. Refuses when the package's folder or any of
        /// its files already exist and aren't ours, or when a DLL of the same name is already somewhere in BepInEx\plugins.
        /// </summary>
        static string LiteConflict(string profileDir, WantedPackage p, string file, HashSet<string> ours)
        {
            var dests = Plan(p.Key, file, p.TrustedLayout).Select(x => x.Dest).Where(d => !Layout.IsConfig(d) && !Layout.IsBlocked(d)).ToList();
            foreach (var kind in new[] { "plugins", "patchers", "core", "monomod" })
            {
                var folder = $"BepInEx/{kind}/{p.Key}";
                if (dests.Any(d => d.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) && Directory.Exists(ZipSafety.Inside(profileDir, folder))
                    && !ours.Any(o => o.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)))
                    return $"your mod manager already has {folder} (the same mod?). Remove it there if you want this version.";
            }
            foreach (var d in dests)
                if (File.Exists(ZipSafety.Inside(profileDir, d)) && !ours.Contains(d)) return $"{d} already exists and isn't ours.";
            var plugins = ZipSafety.Inside(profileDir, "BepInEx/plugins");
            if (Directory.Exists(plugins))
            {
                var dllNames = new HashSet<string>(dests.Where(d => d.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
                foreach (var existing in Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories))
                {
                    var rel = "BepInEx/plugins/" + existing.Substring(plugins.Length + 1).Replace('\\', '/');
                    if (dllNames.Contains(Path.GetFileName(existing)) && !ours.Contains(rel))
                        return $"a plugin with the same file name is already installed ({rel}).";
                }
            }
            return null;
        }

        /// <summary>Every file of a package and where it goes (profile-relative), without writing anything.</summary>
        public static List<(string Rel, string Dest)> Plan(string key, string file, bool trustedLayout)
        {
            if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                return new List<(string, string)> { (Path.GetFileName(file), $"BepInEx/plugins/{key}/{Path.GetFileName(file)}") };
            using (var zip = ZipFile.OpenRead(file))
            {
                var rels = zip.Entries.Select(e => ZipSafety.SafeRelative(e.FullName)).Where(r => r != null).ToList(); // throws on unsafe paths
                // A zip not known to be Thunderstore-format (direct link, Nexus): check what it is, and strip one wrapping folder.
                string prefix = key == Layout.BepInExPackKey || trustedLayout ? "" : Layout.Detect(rels, out _);
                var inner = rels.Where(r => r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && r.Length > prefix.Length).Select(r => r.Substring(prefix.Length));
                // Exactly where Thunderstore Mod Manager / r2modman put each file (ManagerLayout: a port of their install rules).
                return ManagerLayout.Plan(key, inner).Select(kv => (prefix + kv.Value, kv.Key)).ToList();
            }
        }

        /// <summary>Installs one zip (r2modman layout) or a single DLL. Returns the files written (configs excluded).</summary>
        public static List<string> Install(string profileDir, string key, string file, bool trustedLayout, Log log = null)
        {
            var written = new List<string>();
            var plan = Plan(key, file, trustedLayout);
            if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var dest = plan[0].Dest;
                var full = ZipSafety.Inside(profileDir, dest);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.Copy(file, full, true);
                written.Add(dest);
                return written;
            }
            var byRel = plan.ToDictionary(x => x.Rel, x => x.Dest, StringComparer.OrdinalIgnoreCase);
            using (var zip = ZipFile.OpenRead(file))
            {
                foreach (var entry in zip.Entries)
                {
                    var rel = ZipSafety.SafeRelative(entry.FullName);
                    if (rel == null || !byRel.TryGetValue(rel, out var dest)) continue;
                    if (Layout.IsBlocked(dest)) { log?.Warn($"{key}: skipped {rel} (programs and scripts are never installed)"); continue; }
                    var full = ZipSafety.Inside(profileDir, dest);
                    if (Layout.IsConfig(dest) && File.Exists(full)) continue; // keep the user's settings
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    entry.ExtractToFile(full, true);
                    if (!Layout.IsConfig(dest)) written.Add(dest);
                }
            }
            if (!written.Any(w => w.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) && !trustedLayout)
                log?.Warn($"{key}: no DLL in this mod (only data files). That's fine for some mods, but check it is the right file.");
            return written;
        }

        /// <summary>Thunderstore-format layout (used by tests).</summary>
        public static List<string> InstallZip(string profileDir, string key, string zipPath, Log log = null) => Install(profileDir, key, zipPath, true, log);

        /// <summary>
        /// Copies a profile code's settings into the profile: "config/..." goes to BepInEx/config/, "BepInEx/..." keeps its path,
        /// anything else is skipped. Existing files are overwritten (that is what the code is for).
        /// </summary>
        public static int ApplyProfileCodeFiles(string profileDir, string zipPath, Log log)
        {
            int count = 0;
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                ZipSafety.CheckAll(zip);
                foreach (var e in zip.Entries)
                {
                    var rel = ZipSafety.SafeRelative(e.FullName);
                    if (rel == null || rel.Equals("export.r2x", StringComparison.OrdinalIgnoreCase)) continue;
                    string dest = MapCodeFile(rel);
                    if (dest == null || Layout.IsBlocked(dest)) { log.Info($"  skipped {rel} (not a settings file)"); continue; }
                    var full = ZipSafety.Inside(profileDir, dest);
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    e.ExtractToFile(full, true);
                    count++;
                }
            }
            return count;
        }

        public static string MapCodeFile(string rel)
        {
            if (rel.StartsWith("config/", StringComparison.OrdinalIgnoreCase)) return "BepInEx/config/" + rel.Substring(7);
            if (rel.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase) && rel.Split('/').Length > 2) return rel;
            return null;
        }

        /// <summary>Deletes a package's files. A file whose hash changed since we wrote it is left alone (someone else's now).</summary>
        static void DeleteFiles(string profileDir, InstalledPackage p, Log log)
        {
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in p.Files)
            {
                var full = ZipSafety.Inside(profileDir, f);
                if (File.Exists(full))
                {
                    if (p.Hashes != null && p.Hashes.TryGetValue(f, out var h) && Hashing.Sha256File(full) != h)
                    { log?.Warn($"Left {f} in place: it changed since {AppInfo.Name} installed it."); continue; }
                    File.Delete(full);
                }
                for (var d = Path.GetDirectoryName(full); d != null && d.Length > profileDir.Length; d = Path.GetDirectoryName(d)) dirs.Add(d);
            }
            foreach (var d in dirs.OrderByDescending(d => d.Length))
                if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        }

        /// <summary>Lite: removes everything the ledger says we installed, then the ledger itself.</summary>
        public static int RemoveAll(Target target, Log log)
        {
            var state = ProfileState.Load(target.StateFile);
            int n = 0;
            foreach (var p in state.Packages.ToList())
            {
                DeleteFiles(target.ProfileDir, p, log);
                state.Packages.Remove(p);
                state.Save(target.StateFile);
                log.Info($"Removed {p.Key} {p.Version}");
                n++;
            }
            if (File.Exists(target.StateFile)) File.Delete(target.StateFile);
            return n;
        }

        /// <summary>An r2modman-style mods.yml for the app's own profile, so the folder looks like a normal profile.</summary>
        static void WriteModsYml(string profileDir, ProfileState state)
        {
            string Q(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "") + "\"";
            string Part(string[] v, int i) => i < v.Length && int.TryParse(new string(v[i].TakeWhile(char.IsDigit).ToArray()), out var x) ? x.ToString() : "0";
            var sb = new StringBuilder();
            foreach (var p in state.Packages.OrderBy(p => p.Key == Layout.BepInExPackKey ? 0 : 1).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var id = PackageId.Parse(p.Key);
                var v = p.Version.TrimStart('v', 'V').Split('.');
                sb.Append("- manifestVersion: 1\n");
                sb.Append($"  name: {Q(p.Key)}\n  authorName: {Q(id.Namespace)}\n  websiteUrl: {Q(p.WebsiteUrl)}\n  displayName: {Q(id.Name)}\n");
                sb.Append($"  description: {Q(p.Description)}\n  gameVersion: \"0\"\n  networkMode: \"both\"\n  packageType: \"other\"\n  installMode: \"managed\"\n  loaders: []\n");
                sb.Append("  dependencies:" + (p.Dependencies.Count == 0 ? " []\n" : "\n"));
                foreach (var d in p.Dependencies) sb.Append($"    - {Q(d)}\n");
                sb.Append($"  incompatibilities: []\n  optionalDependencies: []\n  versionNumber:\n    major: {Part(v, 0)}\n    minor: {Part(v, 1)}\n    patch: {Part(v, 2)}\n  enabled: true\n");
            }
            File.WriteAllText(Path.Combine(profileDir, "mods.yml"), sb.ToString(), new UTF8Encoding(false));
        }
    }

    /// <summary>Lite mode: profiles of the mod managers people already use.</summary>
    public static class LiteProfiles
    {
        public static IEnumerable<(string Manager, string Name, string Path)> Find()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var roots = new[]
            {
                ("r2modman", System.IO.Path.Combine(appData, "r2modmanPlus-local", "LethalCompany", "profiles")),
                ("Thunderstore Mod Manager", System.IO.Path.Combine(appData, "Thunderstore Mod Manager", "DataFolder", "LethalCompany", "profiles")),
                ("Gale", System.IO.Path.Combine(appData, "com.kesomannen.gale", "lethal-company", "profiles")),
            };
            foreach (var (manager, root) in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                    if (LooksLikeProfile(dir)) yield return (manager, System.IO.Path.GetFileName(dir), dir);
            }
        }

        public static bool LooksLikeProfile(string dir) =>
            File.Exists(System.IO.Path.Combine(dir, "BepInEx", "core", "BepInEx.Preloader.dll")) || Directory.Exists(System.IO.Path.Combine(dir, "BepInEx", "plugins"));

        /// <summary>Whether the profile already has a mod (by its Author-Name folder, or BepInEx itself).</summary>
        public static bool Has(string profile, string key)
        {
            if (key.Equals(Layout.BepInExPackKey, StringComparison.OrdinalIgnoreCase))
                return File.Exists(System.IO.Path.Combine(profile, "BepInEx", "core", "BepInEx.Preloader.dll"));
            return new[] { "plugins", "patchers", "core", "monomod" }.Any(k => Directory.Exists(System.IO.Path.Combine(profile, "BepInEx", k, key)));
        }
    }
}
