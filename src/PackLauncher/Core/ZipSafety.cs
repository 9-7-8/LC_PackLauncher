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
    /// Where each file of a Thunderstore-format zip goes in a profile, the way r2modman lays out BepInEx mods
    /// (same rules as lethal-company/tools/add_mod.py):
    ///  BepInEx/plugins|patchers|core|monomod/X -> BepInEx/&lt;kind&gt;/&lt;Key&gt;/X, BepInEx/config/X -> BepInEx/config/X,
    ///  other root files and folders -> BepInEx/plugins/&lt;Key&gt;/..., and BepInEx-BepInExPack's "BepInExPack/" folder -> profile root.
    /// </summary>
    public static class Layout
    {
        static readonly string[] Kinds = { "plugins", "patchers", "core", "monomod" };
        public const string BepInExPackKey = "BepInEx-BepInExPack";

        /// <summary>Profile-relative destination ('/' separators), or null to skip the file.</summary>
        public static string Map(string key, string rel, bool zipHasBepInExFolder)
        {
            var parts = rel.Split('/');
            if (key == BepInExPackKey)
            {
                // Only the loader: BepInExPack/... goes to the profile root; icon, manifest and readme are skipped.
                if (parts.Length >= 2 && parts[0].Equals("BepInExPack", StringComparison.OrdinalIgnoreCase)) return string.Join("/", parts.Skip(1));
                return null;
            }
            string[] inBase;
            if (zipHasBepInExFolder)
            {
                if (parts[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase)) inBase = parts.Skip(1).ToArray();
                else if (parts.Length > 1 && IsKind(parts[0], true)) return null; // like add_mod.py: root plugins/config/... ignored when a BepInEx folder exists
                else return Plugin(key, parts);
                if (inBase.Length == 0) return null;
                if (inBase.Length == 1) return Plugin(key, inBase); // a loose file directly under BepInEx/
            }
            else inBase = parts;

            if (inBase.Length > 1 && IsKind(inBase[0], true))
            {
                var kind = inBase[0].ToLowerInvariant();
                var rest = string.Join("/", inBase.Skip(1));
                if (kind == "config") return "BepInEx/config/" + rest;
                return $"BepInEx/{kind}/{key}/{rest}";
            }
            if (zipHasBepInExFolder) return Plugin(key, inBase);
            return Plugin(key, parts);
        }

        static bool IsKind(string s, bool includeConfig) =>
            Kinds.Any(k => k.Equals(s, StringComparison.OrdinalIgnoreCase)) || (includeConfig && s.Equals("config", StringComparison.OrdinalIgnoreCase));

        static string Plugin(string key, IEnumerable<string> parts) => $"BepInEx/plugins/{key}/" + string.Join("/", parts);

        public static bool HasBepInExFolder(IEnumerable<string> rels) =>
            rels.Any(r => r.Split('/').Length > 1 && r.Split('/')[0].Equals("BepInEx", StringComparison.OrdinalIgnoreCase));

        static readonly string[] BlockedExtensions = { ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".scr", ".com", ".msi", ".msp", ".lnk", ".reg", ".hta", ".cpl", ".pif" };

        /// <summary>Programs and scripts are never written to disk, even if a mod zip contains them (mods only need DLLs and data).</summary>
        public static bool IsBlocked(string rel) => BlockedExtensions.Any(e => rel.EndsWith(e, StringComparison.OrdinalIgnoreCase));

        /// <summary>Config files are the user's to change: an existing one is never overwritten by a mod's default.</summary>
        public static bool IsConfig(string dest) => dest.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase);
    }
}
