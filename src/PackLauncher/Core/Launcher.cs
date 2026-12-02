using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PackLauncher.Core
{
    /// <summary>
    /// Starts Lethal Company through Steam with BepInEx's doorstop pointed at the profile, the way r2modman does:
    ///   steam.exe -applaunch 1966720 --doorstop-enabled true --doorstop-target-assembly "&lt;profile&gt;\BepInEx\core\BepInEx.Preloader.dll"
    /// The only files written into the game folder are doorstop's own three (winhttp.dll, doorstop_config.ini,
    /// .doorstop_version), copied from the profile's BepInExPack when missing or different, as r2modman does.
    /// r2modman leaves them there (without the launch arguments the game starts unmodded), so this does too;
    /// any different file that was there first is backed up once to %APPDATA%\PackLauncher\game-folder-backup.
    /// </summary>
    public static class Launcher
    {
        public const string AppId = "1966720";
        public const string GameProcessName = "Lethal Company";
        static readonly string[] DoorstopFiles = { "winhttp.dll", "doorstop_config.ini", ".doorstop_version" };

        public static bool GameRunning() => Process.GetProcessesByName(GameProcessName).Length > 0;

        public static string FindSteamExe()
        {
            foreach (var name in new[] { "SteamExe", "SteamPath" })
            {
                var v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", name, null) as string;
                if (string.IsNullOrEmpty(v)) continue;
                var exe = name == "SteamPath" ? Path.Combine(v, "steam.exe") : v;
                exe = exe.Replace('/', '\\');
                if (File.Exists(exe)) return exe;
            }
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steam.exe");
            if (File.Exists(fallback)) return fallback;
            throw new FileNotFoundException("Steam is not installed (or not where Windows says it is).");
        }

        /// <summary>Finds the game folder from Steam's library list and the game's appmanifest.</summary>
        public static string FindGameDir(string steamExe)
        {
            var steamDir = Path.GetDirectoryName(steamExe);
            var libs = new List<string> { steamDir };
            var vdf = Path.Combine(steamDir, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var acf = Path.Combine(lib, "steamapps", $"appmanifest_{AppId}.acf");
                if (!File.Exists(acf)) continue;
                var m = Regex.Match(File.ReadAllText(acf), "\"installdir\"\\s+\"([^\"]+)\"");
                var dir = Path.Combine(lib, "steamapps", "common", m.Success ? m.Groups[1].Value : "Lethal Company");
                if (File.Exists(Path.Combine(dir, GameProcessName + ".exe"))) return dir;
            }
            throw new DirectoryNotFoundException("Lethal Company is not installed in any Steam library on this computer.");
        }

        /// <summary>Launches the game for this profile. Returns the arguments given to Steam.</summary>
        public static string Launch(string profileDir, Log log)
        {
            if (GameRunning()) throw new InvalidOperationException("Lethal Company is already running. Close it first.");
            var preloader = Path.Combine(profileDir, "BepInEx", "core", "BepInEx.Preloader.dll");
            if (!File.Exists(preloader)) throw new FileNotFoundException("BepInEx is not installed in this profile yet. Press Install/Update first.");
            var steam = FindSteamExe();
            var game = FindGameDir(steam);
            log.Info($"Game folder: {game}");
            foreach (var f in DoorstopFiles)
            {
                var src = Path.Combine(profileDir, f);
                if (!File.Exists(src)) throw new FileNotFoundException($"The profile has no {f} (BepInExPack incomplete). Press Install/Update.");
                var dst = Path.Combine(game, f);
                if (File.Exists(dst) && SameBytes(src, dst)) continue;
                if (File.Exists(dst))
                {
                    var backup = Path.Combine(AppInfo.GameBackupDir, f);
                    if (!File.Exists(backup)) { Directory.CreateDirectory(AppInfo.GameBackupDir); File.Copy(dst, backup); log.Info($"Backed up the game folder's {f} to {backup}"); }
                }
                File.Copy(src, dst, true);
                log.Info($"Copied {f} into the game folder (BepInEx's loader, as r2modman does)");
            }
            var args = $"-applaunch {AppId} --doorstop-enabled true --doorstop-target-assembly \"{preloader}\"";
            log.Info($"Starting Lethal Company through Steam: {args}");
            Process.Start(new ProcessStartInfo(steam, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(steam) });
            return args;
        }

        static bool SameBytes(string a, string b)
        {
            var x = new FileInfo(a); var y = new FileInfo(b);
            if (x.Length != y.Length) return false;
            return File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));
        }
    }
}
