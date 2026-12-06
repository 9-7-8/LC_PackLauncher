using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace PackLauncher.Core
{
    public static class ZipSafety
    {
        static readonly char[] Bad = Path.GetInvalidFileNameChars();

        /// <summary>
        /// Turns a zip entry name into a safe relative path with '/' separators, or throws.
        /// Refuses "..", rooted paths, drive letters, ':' (alternate streams) and invalid characters.
        /// Returns null for directory entries.
        /// </summary>
        public static string SafeRelative(string entryName)
        {
            if (entryName == null) throw new InvalidDataException("Zip entry without a name");
            var n = entryName.Replace('\\', '/');
            if (n.EndsWith("/")) return null;
            if (n.StartsWith("/") || n.Contains(":")) throw new InvalidDataException($"Unsafe path in zip: \"{entryName}\"");
            var parts = new List<string>();
            foreach (var p in n.Split('/'))
            {
                if (p.Length == 0 || p == ".") continue;
                if (p == ".." || p.Trim() == ".." ) throw new InvalidDataException($"Unsafe path in zip: \"{entryName}\"");
                if (p.IndexOfAny(Bad) >= 0) throw new InvalidDataException($"Bad character in zip path: \"{entryName}\"");
                if (p.TrimEnd(' ', '.').Length == 0) throw new InvalidDataException($"Unsafe path in zip: \"{entryName}\"");
                parts.Add(p);
            }
            if (parts.Count == 0) return null;
            return string.Join("/", parts);
        }

        /// <summary>A plain file name safe to use in the cache (no folders, no odd characters).</summary>
        public static string SafeFileName(string name)
        {
            var n = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last());
            var sb = new System.Text.StringBuilder();
            foreach (var c in n) sb.Append(Bad.Contains(c) || c == ':' ? '_' : c);
            var r = sb.ToString().Trim(' ', '.');
            if (r.Length == 0) r = "download.zip";
            return r.Length > 120 ? r.Substring(r.Length - 120) : r;
        }

        /// <summary>Joins root and a relative path and checks the result is still inside root.</summary>
        public static string Inside(string root, string relative)
        {
            var fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Path escapes its folder: \"{relative}\"");
            return full;
        }

        /// <summary>Checks every entry of a zip before anything is written.</summary>
        public static void CheckAll(ZipArchive zip)
        {
            foreach (var e in zip.Entries) SafeRelative(e.FullName);
        }

        /// <summary>Extracts a zip into its own folder (created fresh), refusing unsafe paths. Returns the files written.</summary>
        public static List<string> ExtractTo(string zipPath, string folder)
        {
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                CheckAll(zip);
                var written = new List<string>();
                foreach (var e in zip.Entries)
                {
                    var rel = SafeRelative(e.FullName);
                    if (rel == null) continue;
                    var dest = Inside(folder, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest, true);
                    written.Add(rel);
                }
                return written;
            }
        }
    }

    /// <summary>
    /// Checks on mod zips: what a zip not known to be Thunderstore-format holds, blocked file types, config files.
    /// Where each file goes is ManagerLayout (exactly Thunderstore Mod Manager / r2modman's rules).
    /// </summary>
    public static class Layout
    {
        public const string BepInExPackKey = "BepInEx-BepInExPack";

        /// <summary>
        /// Works out how a zip is laid out, for zips that are not known to be Thunderstore-format (direct links, Nexus).
        /// Recognised: manifest.json at the root, a BepInEx/ folder, plugins/ or patchers/ at the root, or DLLs at the root;
        /// also all of those inside one wrapping folder. Returns the wrapping folder to strip ("" or "Folder/").
        /// Anything else throws, listing what the zip holds, rather than guessing.
        /// </summary>
        public static string Detect(List<string> rels, out bool hasBepInEx)
        {
            string prefix = "";
            for (int pass = 0; pass < 2; pass++)
            {
                var inner = rels.Where(r => r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(r => r.Substring(prefix.Length)).ToList();
                var rootFiles = inner.Where(r => !r.Contains("/")).ToList();
                var rootDirs = inner.Where(r => r.Contains("/")).Select(r => r.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (rootFiles.Any(f => f.Equals("winhttp.dll", StringComparison.OrdinalIgnoreCase) || f.Equals("doorstop_config.ini", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("This zip contains BepInEx itself (winhttp.dll / doorstop_config.ini), not a mod. It can't be installed as a mod.");
                hasBepInEx = rootDirs.Any(d => d.Equals("BepInEx", StringComparison.OrdinalIgnoreCase));
                bool known = rootFiles.Any(f => f.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    || hasBepInEx || rootDirs.Any(d => d.Equals("plugins", StringComparison.OrdinalIgnoreCase) || d.Equals("patchers", StringComparison.OrdinalIgnoreCase));
                if (known) return prefix;
                if (pass == 0 && rootFiles.Count == 0 && rootDirs.Count == 1) { prefix = rootDirs[0] + "/"; continue; }
                break;
            }
            var top = rels.Select(r => r.Split('/')[0] + (r.Contains("/") ? "/" : "")).Distinct().Take(12);
            throw new InvalidDataException("Don't know how to install this zip (no manifest.json, BepInEx folder, plugins folder or DLL at its top). It holds: " + string.Join(", ", top));
        }

        static readonly string[] BlockedExtensions = { ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".scr", ".com", ".msi", ".msp", ".lnk", ".reg", ".hta", ".cpl", ".pif" };

        /// <summary>Programs and scripts are never written to disk, even if a mod zip contains them (mods only need DLLs and data).</summary>
        public static bool IsBlocked(string rel) => BlockedExtensions.Any(e => rel.EndsWith(e, StringComparison.OrdinalIgnoreCase));

        /// <summary>Config files are the user's to change: an existing one is never overwritten by a mod's default.</summary>
        public static bool IsConfig(string dest) => dest.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase);
    }
}
