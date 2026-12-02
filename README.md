# Pack Launcher

A small Windows mod manager for **Lethal Company** that installs one modpack from several sources
(Thunderstore and GitHub releases, with room for more) and starts the game with it.
Made to hand to friends: one `.exe`, type the pack name, press **Install / Update**, then **Play**.

Version 0.1.0. Licence: GPL-3.0 (see `LICENSE`).

## For friends: how to use it

1. Download `PackLauncher.exe` and put it anywhere (your Desktop is fine). Nothing to install:
   it uses .NET Framework 4.8, which is already part of Windows 10 and 11.
2. The first time you start it, Windows may show **"Windows protected your PC"** (SmartScreen).
   That happens because the exe is not signed with a paid certificate. Click **More info → Run anyway**.
3. Type the pack name you were given, for example `9-7-8/LC_FriendsPack`, and press **Install / Update**.
4. The first time, it shows every place the pack downloads from and every mod it will install.
   Read it and press **Install** (or Cancel).
5. Press **Play**. Steam starts Lethal Company with the pack's mods.

Each time you start the app it checks the pack again. If something changed (a new mod, a newer
release, a mod removed) it shows the list of changes first, downloads only what changed, and then you can Play.

Your normal game is untouched: start Lethal Company from Steam as usual and it runs without mods.
r2modman or Thunderstore Mod Manager profiles are never touched either.

**Open profile folder** shows where the mods are (`%APPDATA%\PackLauncher\profiles\<pack>`).
Mod settings are in `BepInEx\config` there; the app never overwrites a settings file you changed
(except when the pack's Thunderstore profile code changes; see below).

## The pack file (`pack.json`)

The pack name `owner/repo` means the file `pack.json` on the default branch of
`https://github.com/owner/repo`. You can also type:

- `owner/repo/path/to/file.json` for another file in that repo,
- a full `https://` URL to any pack file (for example a raw.githubusercontent.com link),
- a path to a `.json` file on your computer (handy for testing).

Example:

```json
{
  "name": "Friends Pack",
  "description": "What we play on Fridays",
  "sources": [
    { "type": "thunderstore-code", "code": "019e526e-fdb3-54bc-4738-504a7483c583" },
    { "type": "thunderstore", "mods": ["Evaisa-LethalLib-1.2.0", "AinaVT-LethalConfig"] },
    { "type": "github", "repos": ["9-7-8/LC_ColliderFix", "9-7-8/LC_CrewExpendable@v0.1.2"] }
  ]
}
```

Source types:

| `type` | Fields | What it installs |
|---|---|---|
| `thunderstore-code` | `code`: an r2modman / Thunderstore Mod Manager profile code ("Export profile as code") | Every turned-on mod of that profile at its exact version, plus its settings files (`config/…`). The code is only downloaded, never created. Codes expire after a while: when you make a new one, put it in the pack. |
| `thunderstore` | `mods`: `Author-Mod-1.2.3` (that version) or `Author-Mod` (always the latest) | Those mods from thunderstore.io. |
| `github` | `repos`: `owner/repo` (latest release) or `owner/repo@tag` (that release) | The `.zip` attached to the release. It must be a Thunderstore-format zip (`manifest.json` at the root, plugins in `BepInEx/plugins/…` or at the root). Its `manifest.json` dependencies come from Thunderstore. The mod is named `<owner>-<name>` with `-` in the owner turned into `_` (so `9-7-8` gives `9_7_8-ColliderFix`, the same name as on Thunderstore). |

Rules:

- **Dependencies** of every mod are installed from Thunderstore. A mod that is only there as a dependency
  gets the highest version any installed mod asks for. A mod named in the pack keeps the version the pack gives.
- **Later sources win**: if the same mod is in two sources, the later one is used
  (for example a GitHub release after a profile code replaces that mod's Thunderstore version).
- A mod turned off in a profile code is not installed.
- An unknown `type` stops with "this version doesn't know it", so new kinds of source can be added later
  without older copies doing something wrong. Planned: a direct URL to a zip, a local zip.

## How it launches the game

The same way r2modman does:

1. The pack's mods are in the app's own profile folder, in r2modman's layout
   (`BepInEx/plugins/<Author-Mod>/…`, `BepInEx/patchers/…`, `BepInEx/core/…`, `BepInEx/config/…`, plus `mods.yml`).
   BepInExPack's loader files sit at the profile's root.
2. **Play** copies BepInEx's three doorstop files (`winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`)
   from the profile into the game folder, only if they are missing or different. These are the only files
   it ever writes there. r2modman leaves them in place too: without the launch options below the game starts
   without mods. If a different version was there first, it is backed up once to
   `%APPDATA%\PackLauncher\game-folder-backup`.
3. It runs `steam.exe -applaunch 1966720 --doorstop-enabled true --doorstop-target-assembly "<profile>\BepInEx\core\BepInEx.Preloader.dll"`,
   so BepInEx loads from the profile, not from the game folder.

Steam and the game folder are found through the registry and Steam's library list.
Play refuses to start a second copy if Lethal Company is already running.

## What it does and doesn't do

Does:

- Downloads only from thunderstore.io and github.com (and their download servers), and only the sources the pack lists plus their Thunderstore dependencies.
- Shows every source before the first install, and again whenever the pack's list of sources changes.
- Checks every zip before writing anything: any path with `..`, a drive letter or an absolute path stops the install.
- Keeps a download cache by package and version (`%APPDATA%\PackLauncher\cache`), so nothing is downloaded twice.
- Remembers GitHub release lookups (10 minutes for "latest", 12 hours for a pinned tag) and asks GitHub "has it changed?" after that.
  GitHub allows 60 lookups an hour per internet connection without an account; if that runs out, the app says until when, and uses the last answer it has if there is one.
- Writes a log next to the profile: `%APPDATA%\PackLauncher\profiles\<pack>.log` (and BepInEx's own `LogOutput.log` inside the profile).

Doesn't:

- Run anything it downloaded. Mods only run inside the game, which BepInEx loads. Mods are code: only use packs from people you trust.
- Upload anything, make Thunderstore profile codes, or need an account.
- Change your r2modman / Thunderstore Mod Manager profiles or your normal game.
- Let you pick mods yourself: the pack decides. Remove the profile folder to start fresh.
- Support other games, or Linux / Mac.

## Building

Needs the .NET SDK (8 or later; it builds for .NET Framework 4.8).

```
dotnet build src/PackLauncher/PackLauncher.csproj -c Release
```

The exe is `src/PackLauncher/bin/Release/net48/PackLauncher.exe`: a single file, everything it uses is part of .NET Framework 4.8.

Tests (a separate console tool; none of it goes into the exe):

```
dotnet build tests/PackLauncher.Tests/PackLauncher.Tests.csproj
tests/PackLauncher.Tests/bin/Debug/net48/PackLauncher.Tests.exe unit                     # parser, YAML, zip-safety and layout checks
tests/PackLauncher.Tests/bin/Debug/net48/PackLauncher.Tests.exe install tests/test-pack.json  # a real install, then checks it is up to date
tests/PackLauncher.Tests/bin/Debug/net48/PackLauncher.Tests.exe code <profile code>      # downloads and reads a profile code
tests/PackLauncher.Tests/bin/Debug/net48/PackLauncher.Tests.exe play tests/test-pack.json     # the Play button's code; prints the game's PID
```

Set `PACKLAUNCHER_HOME` to a folder to use it instead of `%APPDATA%\PackLauncher`.

## Renaming

The name is set in two places: the constants in `src/PackLauncher/AppInfo.cs` (`Name`, `FolderName`)
and `AssemblyName` / `Product` in `src/PackLauncher/PackLauncher.csproj`. `FolderName` is the `%APPDATA%` folder,
so change it before friends start using the app.
