using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PackLauncher.Core
{
    public sealed class NexusFile
    {
        public int FileId;
        public string Name, Version, FileName, Category;
        public long Uploaded;
    }

    public sealed class NexusUser { public string Name; public bool IsPremium; }

    public sealed class NexusKeyMissingException : Exception
    {
        public NexusKeyMissingException() : base("This pack has Nexus Mods mods. Press \"Nexus key...\" and paste your personal API key from nexusmods.com (Site preferences → API Keys).") { }
    }

    /// <summary>
    /// The official Nexus Mods API (v1). Every request carries the user's own API key and the Application-Name /
    /// Application-Version headers Nexus asks for. Only api.nexusmods.com and Nexus' download servers are contacted.
    /// The transport can be replaced for tests.
    /// </summary>
    public sealed class NexusClient
    {
        public const string Game = "lethalcompany";
        const string Api = "https://api.nexusmods.com/v1";
        public static readonly string[] ApiHosts = { "api.nexusmods.com" };
        public static readonly string[] DownloadHosts = { ".nexus-cdn.com", ".nexusmods.com" };

        public delegate HttpResult Transport(string url, IDictionary<string, string> headers);

        readonly string apiKey;
        readonly Transport transport;
        NexusUser user;
        readonly Dictionary<int, string> names = new Dictionary<int, string>();

        public NexusClient(string apiKey, Transport transport = null)
        {
            if (string.IsNullOrWhiteSpace(apiKey)) throw new NexusKeyMissingException();
            this.apiKey = apiKey.Trim();
            this.transport = transport ?? ((url, headers) => Http.Get(url, "application/json", headers: headers, extraHosts: ApiHosts));
        }

        public static string ModPage(int modId) => $"https://www.nexusmods.com/{Game}/mods/{modId}";
        public static string FilePage(int modId, int fileId) => $"https://www.nexusmods.com/{Game}/mods/{modId}?tab=files&file_id={fileId}";

        public static string CachePath(int modId, NexusFile f) =>
            Path.Combine(AppInfo.CacheDir, "nexus", modId.ToString(), f.FileId.ToString(), ZipSafety.SafeFileName(f.FileName));

        object GetJson(string path)
        {
            var headers = new Dictionary<string, string>
            {
                ["apikey"] = apiKey,
                ["Application-Name"] = AppInfo.FolderName,
                ["Application-Version"] = AppInfo.Version,
            };
            var r = transport(Api + path, headers);
            switch ((int)r.Status)
            {
                case 200: return Json.Parse(r.Body);
                case 401: throw new InvalidOperationException("Nexus Mods did not accept your API key. Press \"Nexus key...\" and paste it again.");
                case 403: throw new InvalidOperationException("Nexus Mods refused: " + Message(r.Body, "no permission") + (path.Contains("download_link") ? " (Only Premium members get direct downloads; others use the website's Mod Manager Download button.)" : ""));
                case 404: throw new InvalidDataException("Nexus Mods: not found (" + path.Split('?')[0] + "). The mod or file may be hidden, deleted or archived.");
                case 429: throw new InvalidOperationException("Nexus Mods' request limit for your account is used up (they allow a set number per hour and per day). Try again later.");
                default: throw new IOException($"Nexus Mods answered {(int)r.Status}: " + Message(r.Body, ""));
            }
        }

        static string Message(string body, string fallback)
        {
            try { return Json.Str(Json.AsObject(Json.Parse(body)), "message") ?? fallback; } catch (Exception) { return fallback; }
        }

        public NexusUser Validate()
        {
            if (user != null) return user;
            var o = Json.AsObject(GetJson("/users/validate.json")) ?? throw new InvalidDataException("Nexus Mods sent an unexpected answer");
            return user = new NexusUser { Name = Json.Str(o, "name"), IsPremium = o.TryGetValue("is_premium", out var p) && p is bool b && b };
        }

        public bool IsPremium => Validate().IsPremium;

        public string ModName(int modId)
        {
            if (names.TryGetValue(modId, out var n)) return n;
            var o = Json.AsObject(GetJson($"/games/{Game}/mods/{modId}.json"));
            return names[modId] = Json.Str(o, "name") ?? $"mod {modId}";
        }

        public NexusFile PickFile(int modId, int? fileId) => Choose(GetJson($"/games/{Game}/mods/{modId}/files.json"), modId, fileId);

        /// <summary>The pinned file, or else the newest file in the MAIN category.</summary>
        public static NexusFile Choose(object filesJson, int modId, int? fileId)
        {
            var list = Json.AsList(Json.AsObject(filesJson)?.TryGetValue("files", out var f) == true ? f : null)
                ?? throw new InvalidDataException($"Nexus Mods sent no file list for mod {modId}");
            var files = list.Cast<object>().Select(Json.AsObject).Where(x => x != null).Select(x => new NexusFile
            {
                FileId = ToInt(x.TryGetValue("file_id", out var id) ? id : null),
                Name = Json.Str(x, "name"),
                Version = string.IsNullOrWhiteSpace(Json.Str(x, "version")) ? (Json.Str(x, "mod_version") ?? "0") : Json.Str(x, "version"),
                FileName = Json.Str(x, "file_name") ?? "",
                Category = Json.Str(x, "category_name") ?? "",
                Uploaded = ToInt(x.TryGetValue("uploaded_timestamp", out var u) ? u : null),
            }).Where(x => x.FileId > 0).ToList();
            if (fileId != null)
                return files.FirstOrDefault(x => x.FileId == fileId) ?? throw new InvalidDataException($"Nexus mod {modId} has no file {fileId} (removed?). Ask the pack's author to update the pack.");
            return files.Where(x => x.Category.Equals("MAIN", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Uploaded).ThenByDescending(x => x.FileId).FirstOrDefault()
                ?? throw new InvalidDataException($"Nexus mod {modId} has no main file. The pack must name a \"file\".");
        }

        static int ToInt(object o) => o is int i ? i : o is long l ? (int)l : o is decimal d ? (int)d : o is string s && int.TryParse(s, out var p) ? p : 0;

        /// <summary>The download address. Premium members: no link needed. Others: the key and expiry from an nxm:// link.</summary>
        public string DownloadUri(int modId, int fileId, NxmLink link)
        {
            var path = $"/games/{Game}/mods/{modId}/files/{fileId}/download_link.json";
            if (link != null) path += $"?key={Uri.EscapeDataString(link.Key)}&expires={link.Expires}";
            var list = Json.AsList(GetJson(path));
            var uri = list?.Cast<object>().Select(Json.AsObject).Select(x => Json.Str(x, "URI")).FirstOrDefault(x => !string.IsNullOrEmpty(x))
                ?? throw new InvalidDataException("Nexus Mods sent no download address");
            if (!Http.IsAllowed(new Uri(uri), DownloadHosts)) throw new InvalidOperationException("Nexus Mods sent a download address on an unexpected site; refusing it.");
            return uri;
        }
    }

    /// <summary>nxm://lethalcompany/mods/123/files/456?key=...&amp;expires=1700000000&amp;user_id=789</summary>
    public sealed class NxmLink
    {
        public string Game;
        public int ModId, FileId;
        public string Key;
        public long Expires;
        public string UserId;

        static readonly Regex Pattern = new Regex(@"^nxm://([A-Za-z0-9_]+)/mods/(\d{1,9})/files/(\d{1,10})\?(.*)$", RegexOptions.IgnoreCase);

        public static NxmLink Parse(string text)
        {
            var m = Pattern.Match((text ?? "").Trim());
            if (!m.Success) throw new FormatException("Not a Nexus Mods download link (nxm://game/mods/ID/files/ID?key=...).");
            var link = new NxmLink { Game = m.Groups[1].Value.ToLowerInvariant(), ModId = int.Parse(m.Groups[2].Value), FileId = int.Parse(m.Groups[3].Value) };
            foreach (var pair in m.Groups[4].Value.Split('&'))
            {
                var kv = pair.Split(new[] { '=' }, 2);
                if (kv.Length != 2) continue;
                var v = Uri.UnescapeDataString(kv[1]);
                switch (kv[0].ToLowerInvariant())
                {
                    case "key": link.Key = v; break;
                    case "expires": link.Expires = long.TryParse(v, out var e) ? e : 0; break;
                    case "user_id": link.UserId = v; break;
                }
            }
            if (string.IsNullOrEmpty(link.Key) || !Regex.IsMatch(link.Key, "^[A-Za-z0-9_-]{1,200}$")) throw new FormatException("The Nexus link has no valid key.");
            if (link.Expires <= 0) throw new FormatException("The Nexus link has no expiry time.");
            if (link.Game != NexusClient.Game) throw new FormatException($"That Nexus link is for another game ({link.Game}), not Lethal Company.");
            return link;
        }

        public bool Expired(DateTime utcNow) => DateTimeOffset.FromUnixTimeSeconds(Expires).UtcDateTime <= utcNow;
        public override string ToString() => $"nxm link for mod {ModId} file {FileId}"; // never prints the key
    }

    /// <summary>The user's Nexus API key, encrypted with Windows DPAPI for this Windows user only.</summary>
    public static class NexusKeyStore
    {
        static string FilePath => Path.Combine(AppInfo.DataDir, "nexus-key.dat");
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes(AppInfo.FolderName + " Nexus key");

        public static void Save(string key)
        {
            Directory.CreateDirectory(AppInfo.DataDir);
            File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser));
        }

        public static string Load()
        {
            if (!File.Exists(FilePath)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser)); }
            catch (CryptographicException) { return null; }
        }

        public static bool Has => File.Exists(FilePath);
        public static void Clear() { if (File.Exists(FilePath)) File.Delete(FilePath); }
    }

    /// <summary>
    /// Opt-in: makes Windows hand nxm:// links to this app. The one registry write the app makes, only under
    /// HKEY_CURRENT_USER\Software\Classes\nxm (never HKEY_LOCAL_MACHINE). A handler that was there before
    /// (Vortex, Mod Organizer) is saved and put back by Undo.
    /// </summary>
    public static class NxmHandler
    {
        const string KeyPath = @"Software\Classes\nxm";
        static string BackupFile => Path.Combine(AppInfo.DataDir, "nxm-previous-handler.json");

        public static string CommandFor(string exePath) => $"\"{exePath}\" \"%1\"";

        public static string CurrentCommand()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(KeyPath + @"\shell\open\command"))
                return k?.GetValue("") as string;
        }

        public static bool IsOurs(string exePath) => string.Equals(CurrentCommand(), CommandFor(exePath), StringComparison.OrdinalIgnoreCase);

        public static void Register(string exePath)
        {
            var previous = CurrentCommand();
            if (previous != null && !IsOurs(exePath) && !File.Exists(BackupFile))
            {
                Directory.CreateDirectory(AppInfo.DataDir);
                File.WriteAllText(BackupFile, Json.Serialize(new Dictionary<string, string> { ["command"] = previous }));
            }
            using (var k = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                k.SetValue("", "URL:NXM Protocol");
                k.SetValue("URL Protocol", "");
            }
            using (var c = Registry.CurrentUser.CreateSubKey(KeyPath + @"\shell\open\command"))
                c.SetValue("", CommandFor(exePath));
        }

        /// <summary>Puts back the previous handler, or removes ours. Leaves anything that isn't ours alone.</summary>
        public static string Unregister(string exePath)
        {
            if (!IsOurs(exePath)) return "Nexus links are not handled by this app; nothing changed.";
            string previous = null;
            if (File.Exists(BackupFile))
            {
                try { previous = Json.Str(Json.AsObject(Json.Parse(File.ReadAllText(BackupFile))), "command"); } catch (Exception) { previous = null; }
            }
            if (previous != null)
            {
                using (var c = Registry.CurrentUser.CreateSubKey(KeyPath + @"\shell\open\command")) c.SetValue("", previous);
                File.Delete(BackupFile);
                return "Nexus links go back to the program that handled them before.";
            }
            Registry.CurrentUser.DeleteSubKeyTree(KeyPath, false);
            return "Nexus links are no longer handled by this app.";
        }
    }

    /// <summary>nxm:// links handed to a second copy of the app are dropped here for the open window to pick up.</summary>
    public static class NxmInbox
    {
        static string Dir => Path.Combine(AppInfo.DataDir, "nxm-inbox");

        public static void Post(NxmLink link, string raw)
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, $"{DateTime.UtcNow.Ticks}-{link.ModId}-{link.FileId}.txt"), raw.Trim());
        }

        public static List<NxmLink> TakeAll()
        {
            var result = new List<NxmLink>();
            if (!Directory.Exists(Dir)) return result;
            foreach (var f in Directory.GetFiles(Dir, "*.txt").OrderBy(x => x))
            {
                try { result.Add(NxmLink.Parse(File.ReadAllText(f))); }
                catch (FormatException) { }
                catch (IOException) { continue; } // still being written; next time
                try { File.Delete(f); } catch (IOException) { }
            }
            return result;
        }
    }

    public static class Hashing
    {
        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        public static string Short(string s)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
        }
    }

    /// <summary>Reads a Thunderstore manifest.json (if any) from a downloaded zip, for its dependencies.</summary>
    public static class Manifest
    {
        public static void AddDependencies(string path, VersionInfo info)
        {
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return;
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
            {
                ZipSafety.CheckAll(zip);
                var rels = zip.Entries.Select(e => ZipSafety.SafeRelative(e.FullName)).Where(r => r != null).ToList();
                var prefix = Layout.Detect(rels, out _);
                var entry = zip.Entries.FirstOrDefault(e => ZipSafety.SafeRelative(e.FullName)?.Equals(prefix + "manifest.json", StringComparison.OrdinalIgnoreCase) == true);
                if (entry == null) return;
                string text;
                using (var s = new StreamReader(entry.Open(), Encoding.UTF8)) text = s.ReadToEnd();
                IDictionary<string, object> m;
                try { m = Json.AsObject(Json.Parse(text.TrimStart('﻿'))); } catch (Exception) { return; }
                if (m == null) return;
                if (info.Description == null) info.Description = Json.Str(m, "description");
                if (m.TryGetValue("dependencies", out var deps) && Json.AsList(deps) is System.Collections.IList l)
                    foreach (var d in l) if (d is string s2) info.Dependencies.Add(s2);
            }
        }
    }
}
