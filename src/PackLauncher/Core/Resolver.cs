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
        public string Source;      // "thunderstore", "thunderstore-code <code>", "github owner/repo", "dependency"
        public bool FromGitHub;
        public GitHubRepo Repo;     // for GitHub packages
        public string ZipPath;      // GitHub zips are already downloaded while resolving
        public bool Explicit;       // listed in the pack (not only a dependency)
        public string Key => Info.Key;
        public string Version => Info.Version;
    }

    public sealed class Resolution
    {
        public Pack Pack;
        public Dictionary<string, WantedPackage> Packages = new Dictionary<string, WantedPackage>(StringComparer.OrdinalIgnoreCase);
        public List<(string Code, string ZipPath)> ProfileCodes = new List<(string, string)>();
    }

    /// <summary>
    /// Turns a pack into the full list of packages at exact versions.
    /// Rules: a later source overrides an earlier one for the same mod; mods named in the pack keep their version;
    /// anything only needed as a dependency gets the highest version any installed mod asks for.
    /// </summary>
    public static class Resolver
    {
        const int Parallel = 6;

        public static Resolution Resolve(Pack pack, Log log)
        {
            var res = new Resolution { Pack = pack };
            int n = 0;
            foreach (var src in pack.Sources)
            {
                n++;
                switch (src)
                {
                    case ThunderstoreCodeSource code:
                        {
                            log.Info($"Source {n}: Thunderstore profile code {code.Code}");
                            var zip = Thunderstore.ProfileCodeZip(code.Code);
                            var mods = Thunderstore.ReadExport(zip, out var profileName);
                            log.Info($"  profile \"{profileName}\": {mods.Count} mods");
                            foreach (var d in mods.Where(m => !m.Enabled)) log.Info($"  {d.Key} is turned off in that profile: not installed");
                            var infos = Fetch(mods.Where(m => m.Enabled).Select(m => (m.Key, m.Version)).ToList());
                            foreach (var i in infos) Put(res, new WantedPackage { Info = i, Source = "code " + code.Code, Explicit = true }, log);
                            res.ProfileCodes.Add((code.Code, zip));
                            break;
                        }
                    case ThunderstoreSource ts:
                        {
                            log.Info($"Source {n}: {ts.Mods.Count} Thunderstore mods");
                            var infos = new VersionInfo[ts.Mods.Count];
                            RunParallel(Enumerable.Range(0, ts.Mods.Count), i =>
                            {
                                var m = ts.Mods[i];
                                infos[i] = m.Version == null ? Thunderstore.GetLatest(m.Namespace, m.Name) : Thunderstore.GetVersion(m.Namespace, m.Name, m.Version);
                            });
                            foreach (var i in infos) Put(res, new WantedPackage { Info = i, Source = "thunderstore", Explicit = true }, log);
                            break;
                        }
                    case GitHubSource gs:
                        {
                            log.Info($"Source {n}: {gs.Repos.Count} GitHub releases");
                            foreach (var repo in gs.Repos)
                            {
                                var rel = GitHub.GetRelease(repo, log);
                                var zip = GitHub.AssetZip(repo, rel);
                                var info = GitHub.ReadManifest(repo, zip);
                                info.DownloadUrl = rel.AssetUrl;
                                log.Info($"  {repo.Slug}: release {rel.Tag}, {rel.AssetName} -> {info.FullName}");
                                Put(res, new WantedPackage { Info = info, Source = "github " + repo.Slug, FromGitHub = true, Repo = repo, ZipPath = zip, Explicit = true }, log);
                            }
                            break;
                        }
                    default:
                        throw new InvalidOperationException("Unknown source type " + src.Type);
                }
            }
            AddDependencies(res, log);
            return res;
        }

        static void Put(Resolution res, WantedPackage p, Log log)
        {
            if (res.Packages.TryGetValue(p.Key, out var old) && (old.Version != p.Version || old.FromGitHub != p.FromGitHub))
                log.Info($"  {p.Key}: {p.Version} from {p.Source} replaces {old.Version} from {old.Source}");
            res.Packages[p.Key] = p;
        }

        static List<VersionInfo> Fetch(List<(string Key, string Version)> wanted)
        {
            var result = new VersionInfo[wanted.Count];
            RunParallel(Enumerable.Range(0, wanted.Count), i =>
            {
                var id = PackageId.Parse(wanted[i].Key);
                result[i] = Thunderstore.GetVersion(id.Namespace, id.Name, wanted[i].Version);
            });
            return result.ToList();
        }

        static void AddDependencies(Resolution res, Log log)
        {
            for (int round = 0; round < 50; round++)
            {
                // the highest version each not-listed package is asked for
                var need = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in res.Packages.Values)
                    foreach (var dep in p.Info.Dependencies)
                    {
                        if (!PackageId.TryParse(dep, out var id, out var err) || id.Version == null) { log.Warn($"{p.Key}: ignoring odd dependency \"{dep}\""); continue; }
                        if (res.Packages.TryGetValue(id.Key, out var have) && (have.Explicit || Versions.Compare(have.Version, id.Version) >= 0)) continue;
                        if (!need.TryGetValue(id.Key, out var v) || Versions.Compare(id.Version, v) > 0) need[id.Key] = id.Version;
                    }
                if (need.Count == 0) { Prune(res); return; }
                foreach (var i in Fetch(need.Select(kv => (kv.Key, kv.Value)).ToList()))
                    res.Packages[i.Key] = new WantedPackage { Info = i, Source = "dependency", Explicit = false };
            }
            throw new InvalidDataException("Dependencies did not settle after 50 rounds");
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
                    if (PackageId.TryParse(dep, out var id, out _) && res.Packages.TryGetValue(id.Key, out var d)) stack.Push(d);
            }
            foreach (var k in res.Packages.Keys.Where(k => !keep.Contains(k)).ToList()) res.Packages.Remove(k);
        }

        static void RunParallel(IEnumerable<int> items, Action<int> body)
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
