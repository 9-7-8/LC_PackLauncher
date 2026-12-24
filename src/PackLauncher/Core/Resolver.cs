using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace PackLauncher.Core
{
    /// <summary>A package the profile should have.</summary>
    public sealed class WantedPackage
    {
        public VersionInfo Info;
        public string Source;       // "thunderstore", "code <code>", "github owner/repo", "url <host>", "nexus <id> file <id>", "dependency"
        public string Identity;     // what exactly is installed; a change means reinstall even at the same version
        public bool Explicit;       // listed in the pack (not only a dependency)
        public bool IsThunderstore; // comes from thunderstore.io (a Thunderstore mod manager installs these in Lite mode)
        public bool TrustedLayout;  // Thunderstore-format zip (Thunderstore, GitHub releases)
        public Func<string> Fetch;  // local path of the zip or dll, downloading it if needed
        public string DisplayName;
        public int NexusModId;
        public NexusFile NexusFile;
        public bool NeedsManualDownload;
        public string Key => Info.Key;
        public string Version => Info.Version;

        public static WantedPackage FromThunderstore(VersionInfo i, string source, bool isExplicit) => new WantedPackage
        {
            Info = i, Source = source, Identity = "thunderstore", Explicit = isExplicit, IsThunderstore = true, TrustedLayout = true,
            Fetch = () => Thunderstore.PackageZip(i),
        };
    }

    public sealed class Resolution
    {
        public Pack Pack;
        public Dictionary<string, WantedPackage> Packages = new Dictionary<string, WantedPackage>(StringComparer.OrdinalIgnoreCase);
        public List<(string Code, string ZipPath)> ProfileCodes = new List<(string, string)>();
        /// <summary>Lite mode: Thunderstore dependencies the user's own mod manager must install.</summary>
        public List<string> Missing = new List<string>();
        /// <summary>Replacements already warned about (each is said once).</summary>
        public HashSet<string> WarnedReplacements = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>For each of the pack's sources (same order), the packages it put, in its own order; null if it was skipped or failed.</summary>
        public List<List<WantedPackage>> BySource = new List<List<WantedPackage>>();
        /// <summary>keepGoing only (the pack view): why a source (by index from 0), or the dependency step (key -1), failed.</summary>
        public Dictionary<int, string> Errors = new Dictionary<int, string>();
    }

    /// <summary>
    /// Turns a pack into the full list of packages at exact versions.
    /// Rules: a later source overrides an earlier one for the same mod; mods named in the pack keep their version;
    /// anything only needed as a dependency gets the highest version any installed mod asks for.
    /// In Lite mode Thunderstore sources are skipped and Thunderstore dependencies are only checked, not installed.
    /// </summary>
    public static class Resolver
    {
        const int Parallel = 6;

        /// <summary>
        /// keepGoing (the pack view only): a source that fails is noted in Errors and the others still resolve,
        /// so one bad entry doesn't hide the whole tree. Installs never use it: there any error stops.
        /// </summary>
        public static Resolution Resolve(Pack pack, Log log, Func<NexusClient> nexus, string liteProfile = null, bool keepGoing = false)
        {
            var res = new Resolution { Pack = pack };
            var ctx = new ResolveContext(log, res, liteProfile != null, nexus);
            foreach (var src in pack.Sources)
            {
                ctx.Index++;
                res.BySource.Add(null);
                if (ctx.Lite && src.ThunderstoreOnly) { log.Info($"Source {ctx.Index} ({src.Type}): skipped in Lite mode (your mod manager installs those)"); continue; }
                res.BySource[ctx.Index - 1] = new List<WantedPackage>();
                try { src.Resolve(ctx); }
                catch (Exception e) when (keepGoing)
                {
                    log.Error($"Source {ctx.Index} ({src.Type}): {e.Message}");
                    res.Errors[ctx.Index - 1] = e.Message;
                    res.BySource[ctx.Index - 1] = null;
                }
            }
            try
            {
                if (liteProfile == null) AddDependencies(res, log);
                else CheckDependencies(res, liteProfile, log);
            }
            catch (Exception e) when (keepGoing)
            {
                log.Error("Dependencies: " + e.Message);
                res.Errors[-1] = e.Message;
            }
            return res;
        }

        public static List<VersionInfo> FetchVersions(List<(string Key, string Version)> wanted)
        {
            var result = new VersionInfo[wanted.Count];
            RunParallel(Enumerable.Range(0, wanted.Count), i =>
            {
                var id = PackageId.Parse(wanted[i].Key);
                result[i] = Thunderstore.GetVersion(id.Namespace, id.Name, wanted[i].Version);
            });
            return result.ToList();
        }

        static IEnumerable<PackageId> Deps(Resolution res, WantedPackage p, Log log)
        {
            foreach (var dep in p.Info.Dependencies)
            {
                if (!PackageId.TryParse(dep, out var id, out _) || id.Version == null) { log.Warn($"{p.Key}: ignoring odd dependency \"{dep}\""); continue; }
                if (Replacement(res, id.Key, log) != null) continue; // the pack's replacement stands in for it
                yield return id;
            }
        }

        /// <summary>
        /// Loader packs made for other games or other BepInEx builds (bbepis-BepInExPack is the generic pack, the
        /// RiskofThunder ones are Risk of Rain 2's). Some mods (cosmetics often) name them as dependencies by mistake.
        /// The game's own BepInEx-BepInExPack stands in for them, always, whichever mod asks: installing them next to it
        /// puts a second BepInEx (and RoR2's patches) into the profile. A pack that lists one itself still gets it.
        /// </summary>
        public static readonly Dictionary<string, string> LoaderReplaces = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bbepis-BepInExPack"] = Layout.BepInExPackKey,
            ["RiskofThunder-RoR2BepInExPack"] = Layout.BepInExPackKey,
            ["RiskofThunder-BepInEx_GUI"] = Layout.BepInExPackKey,
            ["RiskofThunder-FixPluginTypesSerialization"] = Layout.BepInExPackKey,
        };

        /// <summary>The pack's replacement for an original, if the pack has one and it is in the pack; otherwise null.
        /// The loader packs above always map to BepInEx-BepInExPack (never installed as a dependency).</summary>
        public static string Replacement(Resolution res, string key, Log log = null)
        {
            if (LoaderReplaces.TryGetValue(key, out var loader) && (res.Pack == null || !res.Pack.Replaces.ContainsKey(key)))
            {
                if (log != null && res.WarnedReplacements.Add(key)) log.Info($"Leaving out {key}: a mod lists it, but it is another game's loader pack; {loader} stands in for it.");
                return loader;
            }
            if (res.Pack == null || !res.Pack.Replaces.TryGetValue(key, out var to)) return null;
            if (res.Packages.ContainsKey(to)) return to;
            if (log != null && res.WarnedReplacements.Add(key)) log.Warn($"The pack says {to} replaces {key}, but {to} isn't in the pack; installing {key} instead.");
            return null;
        }

        public static void AddDependencies(Resolution res, Log log)
        {
            for (int round = 0; round < 50; round++)
            {
                // the highest version each not-listed package is asked for
                var need = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in res.Packages.Values)
                    foreach (var id in Deps(res, p, log))
                    {
                        if (res.Packages.TryGetValue(id.Key, out var have) && (have.Explicit || Versions.Compare(have.Version, id.Version) >= 0)) continue;
                        if (!need.TryGetValue(id.Key, out var v) || Versions.Compare(id.Version, v) > 0) need[id.Key] = id.Version;
                    }
                if (need.Count == 0) { Prune(res); return; }
                foreach (var i in FetchVersions(need.Select(kv => (kv.Key, kv.Value)).ToList()))
                    res.Packages[i.Key] = WantedPackage.FromThunderstore(i, "dependency", false);
            }
            throw new InvalidDataException("Dependencies did not settle after 50 rounds");
        }

        /// <summary>Lite: every dependency must be in the pack's own mods or already in the profile.</summary>
        static void CheckDependencies(Resolution res, string profile, Log log)
        {
            var need = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in res.Packages.Values)
                foreach (var id in Deps(res, p, log))
                    if (!res.Packages.ContainsKey(id.Key) && (!need.TryGetValue(id.Key, out var v) || Versions.Compare(id.Version, v) > 0)) need[id.Key] = id.Version;
            foreach (var kv in need.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                if (!LiteProfiles.Has(profile, kv.Key))
                    res.Missing.Add($"{kv.Key} (version {kv.Value} or newer)");
            foreach (var m in res.Missing) log.Warn($"Install {m} in your mod manager: a mod in this pack needs it.");
        }

        /// <summary>Drops dependencies nothing needs any more (left behind when a higher version replaced one).</summary>
        static void Prune(Resolution res)
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<WantedPackage>(res.Packages.Values.Where(p => p.Explicit));
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                if (!keep.Add(p.Key)) continue;
                foreach (var dep in p.Info.Dependencies)
                    if (PackageId.TryParse(dep, out var id, out _) && res.Packages.TryGetValue(Replacement(res, id.Key) ?? id.Key, out var d)) stack.Push(d);
            }
            foreach (var k in res.Packages.Keys.Where(k => !keep.Contains(k)).ToList()) res.Packages.Remove(k);
        }

        public static void RunParallel(IEnumerable<int> items, Action<int> body)
        {
            var errors = new List<Exception>();
            System.Threading.Tasks.Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = Parallel }, i =>
            {
                try { body(i); }
                catch (Exception e) { lock (errors) errors.Add(e); }
            });
            if (errors.Count == 1) throw errors[0];
            if (errors.Count > 1) throw new InvalidDataException(string.Join("\n", errors.Select(e => e.Message).Distinct()));
        }
    }
}
