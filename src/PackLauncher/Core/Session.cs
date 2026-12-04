using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PackLauncher.Core
{
    /// <summary>One pack: read it, work out what changes, apply, launch. Used by the window (and the test tool).</summary>
    public sealed class Session
    {
        public PackLocation Location { get; private set; }
        public Pack Pack { get; private set; }
        public Resolution Resolution { get; private set; }
        public Plan Plan { get; private set; }
        public Target Target { get; private set; }
        public string ProfileDir => Target?.ProfileDir;
        public Log Log { get; }
        /// <summary>Makes the Nexus client; the window asks for the key here. Default: the saved key.</summary>
        public Func<NexusClient> NexusFactory = () => new NexusClient(NexusKeyStore.Load());
        NexusClient nexus;

        public Session(Log log) { Log = log; }

        public static string ProfileDirFor(PackLocation loc) => Path.Combine(AppInfo.ProfilesDir, loc.Slug);

        public NexusClient Nexus => nexus ?? (nexus = NexusFactory());

        /// <summary>The pack file's text, from this computer or from GitHub (used by Check and by the pack view).</summary>
        public static string ReadPackJson(PackLocation location, Log log)
        {
            if (location.LocalPath != null) { log.Info($"Reading {location.LocalPath}"); return File.ReadAllText(location.LocalPath); }
            log.Info($"Reading {location.Url}");
            var r = Http.Get(location.Url);
            if (r.Status == System.Net.HttpStatusCode.NotFound)
                throw new FileNotFoundException($"No pack file at {location.Url}. Check the pack name (owner/repo, or owner/repo/path/to/pack), and that the repo is public and has that file.");
            if (r.Status != System.Net.HttpStatusCode.OK) throw new IOException($"Could not read the pack file: {(int)r.Status} {r.Status} from {location.Url}");
            return r.Body;
        }

        /// <summary>
        /// Reads the pack, resolves every package to an exact version, and compares with what is installed.
        /// liteProfile: a mod manager's profile folder (Lite mode), or null for the app's own profile (Full mode).
        /// </summary>
        public void Check(string input, string liteProfile = null)
        {
            Location = PackLocation.Parse(input);
            Target = liteProfile == null
                ? new Target { ProfileDir = ProfileDirFor(Location), Lite = false }
                : new Target { ProfileDir = Path.GetFullPath(liteProfile), Lite = true };
            Log.SetFile(Target.Lite
                ? Path.Combine(AppInfo.DataDir, "lite-logs", PackLocation.Sanitize(Path.GetFileName(Target.ProfileDir)) + ".log")
                : Target.ProfileDir + ".log");
            Log.Info($"{AppInfo.Name} {AppInfo.Version}: checking pack {Location.Input}" + (Target.Lite ? $" (Lite mode, into {Target.ProfileDir})" : ""));
            if (Target.Lite && !LiteProfiles.LooksLikeProfile(Target.ProfileDir))
                throw new DirectoryNotFoundException("That folder is not a BepInEx profile (no BepInEx\\plugins or BepInEx\\core).");
            Pack = PackParser.Parse(ReadPackJson(Location, Log));
            Log.Info($"Pack \"{Pack.Name ?? Location.Slug}\": {Pack.Sources.Count} sources");
            Resolution = Resolver.Resolve(Pack, Log, () => Nexus, Target.Lite ? Target.ProfileDir : null);
            var state = ProfileState.Load(Target.StateFile);
            if (Target.Lite && state.PackInput != null && state.PackInput != Location.Input)
                Log.Warn($"This profile was set up for pack {state.PackInput}; switching it to {Location.Input} replaces those mods.");
            Plan = Installer.MakePlan(Resolution, state);
            Log.Info($"{Resolution.Packages.Count} packages in the pack; {Plan.Changes.Count} changes");
            foreach (var c in Plan.Changes) Log.Info("  " + c);
        }

        /// <summary>Nexus mods that must be downloaded by hand (free accounts) before Apply.</summary>
        public List<WantedPackage> PendingNexusDownloads() =>
            Plan.Changes.Where(c => c.Kind == ChangeKind.Add || c.Kind == ChangeKind.Update)
                .Select(c => Resolution.Packages[c.Key]).Where(p => p.NeedsManualDownload && !File.Exists(NexusClient.CachePath(p.NexusModId, p.NexusFile))).ToList();

        /// <summary>Uses an nxm:// link from the website to download one pending Nexus file. Returns the package, or null if the link isn't for this pack.</summary>
        public WantedPackage DownloadFromLink(NxmLink link)
        {
            var p = Resolution?.Packages.Values.FirstOrDefault(x => x.NexusFile != null && x.NexusModId == link.ModId && x.NexusFile.FileId == link.FileId);
            if (p == null) { Log.Warn($"Ignored a Nexus link for mod {link.ModId} file {link.FileId}: it isn't the file this pack asks for."); return null; }
            if (link.Expired(DateTime.UtcNow)) throw new InvalidOperationException($"The Nexus link for {p.DisplayName} has expired. Click Mod Manager Download again.");
            var uri = Nexus.DownloadUri(link.ModId, link.FileId, link);
            Http.Download(uri, NexusClient.CachePath(p.NexusModId, p.NexusFile), NexusClient.DownloadHosts);
            Log.Info($"Downloaded {p.NexusFile.FileName} for {p.DisplayName} from Nexus Mods");
            return p;
        }

        public void Apply() => Installer.Apply(Resolution, Plan, Target, Location, Log);

        public string Play()
        {
            if (Target.Lite) throw new InvalidOperationException("In Lite mode, start the game from your own mod manager.");
            return Launcher.Launch(ProfileDir, Log);
        }

        /// <summary>The text shown before installing: every source (first time, or when sources changed) and every change.</summary>
        public string ConfirmText()
        {
            var lines = new List<string>();
            if (Target.Lite) { lines.Add($"Lite mode: adding mods to {Target.ProfileDir}"); lines.Add(""); }
            if (Plan.SourcesNeedApproval)
            {
                lines.Add("This pack downloads from these sources (and their dependencies from thunderstore.io):");
                lines.AddRange(Pack.DescribeSources().Select(s => "  " + s));
                lines.Add("");
                lines.Add("Mods are DLLs that run inside the game. Only install packs from people you trust.");
                lines.Add("");
            }
            if (Resolution.Missing.Count > 0)
            {
                lines.Add("Install these in your mod manager too (mods in this pack need them):");
                lines.AddRange(Resolution.Missing.Select(m => "  " + m));
                lines.Add("");
            }
            if (Plan.Changes.Count == 0) lines.Add("Nothing to change.");
            else
            {
                lines.Add("Changes:");
                lines.AddRange(Plan.Changes.Select(c => "  " + c));
            }
            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>Remembers the last pack and mode, so the app can check it on start.</summary>
    public sealed class Settings
    {
        public string LastPack { get; set; }
        public bool Lite { get; set; }
        public string LiteProfile { get; set; }

        public static Settings Load()
        {
            try { return File.Exists(AppInfo.SettingsFile) ? Json.Deserialize<Settings>(File.ReadAllText(AppInfo.SettingsFile)) ?? new Settings() : new Settings(); }
            catch (Exception) { return new Settings(); }
        }

        public void Save()
        {
            Directory.CreateDirectory(AppInfo.DataDir);
            File.WriteAllText(AppInfo.SettingsFile, Json.Serialize(this));
        }
    }
}
