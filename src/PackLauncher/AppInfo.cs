// Pack Launcher - installs a Lethal Company modpack from several sources and launches it.
// Copyright (C) 2026 9-7-8
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU General Public License as published by the Free Software Foundation, either version 3 of the
// License, or (at your option) any later version. See LICENSE.
using System;
using System.IO;

namespace PackLauncher
{
    /// <summary>
    /// Everything that names the app. To rename it, change these three constants and
    /// AssemblyName/Product in PackLauncher.csproj (see README, "Renaming").
    /// </summary>
    public static class AppInfo
    {
        public const string Name = "Pack Launcher";        // shown in the window and dialogs
        public const string FolderName = "PackLauncher";   // %APPDATA%\<FolderName>
        public const string Version = "0.1.1";

        public static string UserAgent => $"{FolderName}/{Version} (Lethal Company modpack installer)";

        /// <summary>%APPDATA%\PackLauncher (override with PACKLAUNCHER_HOME for tests).</summary>
        public static string DataDir
        {
            get
            {
                var overrideDir = Environment.GetEnvironmentVariable("PACKLAUNCHER_HOME");
                if (!string.IsNullOrEmpty(overrideDir)) return overrideDir;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), FolderName);
            }
        }

        public static string ProfilesDir => Path.Combine(DataDir, "profiles");
        public static string CacheDir => Path.Combine(DataDir, "cache");
        public static string SettingsFile => Path.Combine(DataDir, "settings.json");
        public static string GameBackupDir => Path.Combine(DataDir, "game-folder-backup");
    }
}
