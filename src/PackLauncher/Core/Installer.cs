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
        public string Description { get; set; }
        public string WebsiteUrl { get; set; }
        public List<string> Dependencies { get; set; } = new List<string>();
        /// <summary>Profile-relative files this package put there (config files excluded: those are never deleted).</summary>
        public List<string> Files { get; set; } = new List<string>();
    }

    public sealed class ProfileState
    {
        public string PackInput { get; set; }
        public string PackName { get; set; }
        public string ApprovedSources { get; set; }
        public List<string> AppliedCodes { get; set; } = new List<string>();
        public List<InstalledPackage> Packages { get; set; } = new List<InstalledPackage>();

        public const string FileName = "packlauncher-state.json";

        public static ProfileState Load(string profileDir)
        {
            var f = Path.Combine(profileDir, FileName);
            if (!File.Exists(f)) return new ProfileState();
            return Json.Deserialize<ProfileState>(File.ReadAllText(f)) ?? new ProfileState();
        }

        public void Save(string profileDir)
        {
            Directory.CreateDirectory(profileDir);
            var f = Path.Combine(profileDir, FileName);
            File.WriteAllText(f + ".tmp", Json.Serialize(this));
            if (File.Exists(f)) File.Delete(f);
            File.Move(f + ".tmp", f);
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
                case ChangeKind.Update: return $"~ update  {Key} {OldVersion} -> {NewVersion}  ({Source})";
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

    public static class Installer
    {
        public static Plan MakePlan(Resolution res, ProfileState state)
        {
            var plan = new Plan { SourcesNeedApproval = state.ApprovedSources != res.Pack.SourcesFingerprint() };
            var have = state.Packages.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var w in res.Packages.Values.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!have.TryGetValue(w.Key, out var h)) plan.Changes.Add(new Change { Kind = ChangeKind.Add, Key = w.Key, NewVersion = w.Version, Source = w.Source });
                else if (h.Version != w.Version || IsGitHub(h.Source) != w.FromGitHub)
                    plan.Changes.Add(new Change { Kind = ChangeKind.Update, Key = w.Key, OldVersion = h.Version, NewVersion = w.Version, Source = w.Source });
            }
            foreach (var h in state.Packages.Where(h => !res.Packages.ContainsKey(h.Key)).OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
                plan.Changes.Add(new Change { Kind = ChangeKind.Remove, Key = h.Key, OldVersion = h.Version });
            foreach (var c in res.ProfileCodes.Where(c => !state.AppliedCodes.Contains(c.Code)))
                plan.Changes.Add(new Change { Kind = ChangeKind.Settings, Key = c.Code });
            return plan;
        }

        static bool IsGitHub(string source) => source != null && source.StartsWith("github ");

        /// <summary>Downloads what changed (in parallel), then installs it one package at a time, saving state after each.</summary>
        public static void Apply(Resolution res, Plan plan, string profileDir, PackLocation loc, Log log)
        {
            Directory.CreateDirectory(profileDir);
            var state = ProfileState.Load(profileDir);
            state.PackInput = loc.Input;
            state.PackName = res.Pack.Name;
            state.ApprovedSources = res.Pack.SourcesFingerprint();
            state.Save(profileDir);

            var toInstall = plan.Changes.Where(c => c.Kind == ChangeKind.Add || c.Kind == ChangeKind.Update).Select(c => res.Packages[c.Key]).ToList();
            var zips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            if (toInstall.Count > 0) log.Info($"Getting {toInstall.Count(p => p.ZipPath == null)} Thunderstore packages (downloaded only if not in the cache yet)...");
            Parallel.ForEach(toInstall, new ParallelOptions { MaxDegreeOfParallelism = 4 }, p =>
            {
                try
                {
                    var z = p.ZipPath ?? Thunderstore.PackageZip(p.Info);
                    lock (zips) zips[p.Key] = z;
                }
                catch (Exception e) { lock (errors) errors.Add($"{p.Info.FullName}: {e.Message}"); }
            });
            if (errors.Count > 0) throw new IOException("Some downloads failed, nothing was changed:\n" + string.Join("\n", errors));

            foreach (var c in plan.Changes.Where(c => c.Kind == ChangeKind.Remove))
            {
                var h = state.Packages.First(p => p.Key.Equals(c.Key, StringComparison.OrdinalIgnoreCase));
                DeleteFiles(profileDir, h.Files);
                state.Packages.Remove(h);
                state.Save(profileDir);
                log.Info($"Removed {c.Key} {c.OldVersion}");
            }

            foreach (var p in toInstall.OrderBy(p => p.Key == Layout.BepInExPackKey ? 0 : 1).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var old = state.Packages.FirstOrDefault(h => h.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase));
                if (old != null) { DeleteFiles(profileDir, old.Files); state.Packages.Remove(old); }
                var files = InstallZip(profileDir, p.Key, zips[p.Key], log);
                state.Packages.Add(new InstalledPackage
                {
                    Key = p.Key, Version = p.Version, Source = p.Source, Description = p.Info.Description,
                    WebsiteUrl = p.Info.WebsiteUrl, Dependencies = p.Info.Dependencies.ToList(), Files = files,
                });
                state.Save(profileDir);
                log.Info($"Installed {p.Info.FullName} ({p.Source})");
            }

            foreach (var c in plan.Changes.Where(c => c.Kind == ChangeKind.Settings))
            {
                var zip = res.ProfileCodes.First(x => x.Code == c.Key).ZipPath;
                int count = ApplyProfileCodeFiles(profileDir, zip, log);
                state.AppliedCodes.Add(c.Key);
                state.Save(profileDir);
                log.Info($"Applied {count} settings files from profile code {c.Key}");
            }

            WriteModsYml(profileDir, state);
            log.Info("Profile is up to date.");
        }

        /// <summary>Installs one Thunderstore-format zip in the r2modman layout. Returns the files written (configs excluded).</summary>
        public static List<string> InstallZip(string profileDir, string key, string zipPath, Log log = null)
        {
            var written = new List<string>();
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                var rels = zip.Entries.Select(e => (Entry: e, Rel: ZipSafety.SafeRelative(e.FullName))).Where(x => x.Rel != null).ToList(); // throws on unsafe paths before anything is written
                bool hasBep = Layout.HasBepInExFolder(rels.Select(x => x.Rel));
                foreach (var (entry, rel) in rels)
                {
                    var dest = Layout.Map(key, rel, hasBep);
                    if (dest == null) continue;
                    if (Layout.IsBlocked(dest)) { log?.Warn($"{key}: skipped {rel} (programs and scripts are never installed)"); continue; }
                    var full = ZipSafety.Inside(profileDir, dest);
                    if (Layout.IsConfig(dest) && File.Exists(full)) continue; // keep the user's settings
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    entry.ExtractToFile(full, true);
                    if (!Layout.IsConfig(dest)) written.Add(dest);
                }
            }
            return written;
        }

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

        static void DeleteFiles(string profileDir, IEnumerable<string> files)
        {
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                var full = ZipSafety.Inside(profileDir, f);
                if (File.Exists(full)) File.Delete(full);
                for (var d = Path.GetDirectoryName(full); d != null && d.Length > profileDir.Length; d = Path.GetDirectoryName(d)) dirs.Add(d);
            }
            foreach (var d in dirs.OrderByDescending(d => d.Length))
                if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        }

        /// <summary>An r2modman-style mods.yml, so the folder looks like a normal profile.</summary>
        static void WriteModsYml(string profileDir, ProfileState state)
        {
            string Q(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "") + "\"";
            var sb = new StringBuilder();
            foreach (var p in state.Packages.OrderBy(p => p.Key == Layout.BepInExPackKey ? 0 : 1).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                var id = PackageId.Parse(p.Key);
                var v = p.Version.Split('.');
                sb.Append("- manifestVersion: 1\n");
                sb.Append($"  name: {Q(p.Key)}\n  authorName: {Q(id.Namespace)}\n  websiteUrl: {Q(p.WebsiteUrl)}\n  displayName: {Q(id.Name)}\n");
                sb.Append($"  description: {Q(p.Description)}\n  gameVersion: \"0\"\n  networkMode: \"both\"\n  packageType: \"other\"\n  installMode: \"managed\"\n  loaders: []\n");
                sb.Append("  dependencies:" + (p.Dependencies.Count == 0 ? " []\n" : "\n"));
                foreach (var d in p.Dependencies) sb.Append($"    - {Q(d)}\n");
                sb.Append($"  incompatibilities: []\n  optionalDependencies: []\n  versionNumber:\n    major: {v[0]}\n    minor: {v[1]}\n    patch: {v[2]}\n  enabled: true\n");
            }
            File.WriteAllText(Path.Combine(profileDir, "mods.yml"), sb.ToString(), new UTF8Encoding(false));
        }
    }
}
