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
        public string ProfileDir { get; private set; }
        public Log Log { get; }

        public Session(Log log) { Log = log; }

        public static string ProfileDirFor(PackLocation loc) => Path.Combine(AppInfo.ProfilesDir, loc.Slug);

        /// <summary>Reads the pack, resolves every package to an exact version, and compares with what is installed.</summary>
        public void Check(string input)
        {
            Location = PackLocation.Parse(input);
            ProfileDir = ProfileDirFor(Location);
            Log.SetFile(ProfileDir + ".log");
            Log.Info($"{AppInfo.Name} {AppInfo.Version}: checking pack {Location.Input}");
            string json;
            if (Location.LocalPath != null) { Log.Info($"Reading {Location.LocalPath}"); json = File.ReadAllText(Location.LocalPath); }
            else
            {
                Log.Info($"Reading {Location.Url}");
                var r = Http.Get(Location.Url);
                if (r.Status == System.Net.HttpStatusCode.NotFound)
                    throw new FileNotFoundException($"No pack file at {Location.Url}. Check the pack name (owner/repo), and that the repo is public and has pack.json.");
                if (r.Status != System.Net.HttpStatusCode.OK) throw new IOException($"Could not read the pack file: {(int)r.Status} {r.Status} from {Location.Url}");
                json = r.Body;
            }
            Pack = PackParser.Parse(json);
            Log.Info($"Pack \"{Pack.Name ?? Location.Slug}\": {Pack.Sources.Count} sources");
            Resolution = Resolver.Resolve(Pack, Log);
            var state = ProfileState.Load(ProfileDir);
            Plan = Installer.MakePlan(Resolution, state);
            Log.Info($"{Resolution.Packages.Count} packages in the pack; {Plan.Changes.Count} changes");
            foreach (var c in Plan.Changes) Log.Info("  " + c);
        }

        public void Apply() => Installer.Apply(Resolution, Plan, ProfileDir, Location, Log);

        public string Play() => Launcher.Launch(ProfileDir, Log);

        /// <summary>The text shown before installing: every source (first time, or when sources changed) and every change.</summary>
        public string ConfirmText()
        {
            var lines = new List<string>();
            if (Plan.SourcesNeedApproval)
            {
                lines.Add($"This pack downloads from these sources (and their dependencies from thunderstore.io):");
                lines.AddRange(Pack.DescribeSources().Select(s => "  " + s));
                lines.Add("");
                lines.Add($"Mods are DLLs that run inside the game. Only install packs from people you trust.");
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

    /// <summary>Remembers the last pack typed in, so the app can check it on start.</summary>
    public sealed class Settings
    {
        public string LastPack { get; set; }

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
