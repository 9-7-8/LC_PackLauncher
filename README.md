# Pack Launcher

A small Windows mod manager for **Lethal Company**. It installs one modpack from several kinds of source
(Thunderstore, GitHub releases, Nexus Mods and direct links) and starts the game with it.
It's made to hand to friends: one `.exe`. Type the pack name, press **Install / Update**, then **Play**.

Version 0.2.2 (pre-release: tested by its author on one PC, not yet by friends). Licence: GPL-3.0 (see `LICENSE`). What changed in each version: [Changes](#changes).

## For friends: how to use it

1. Download the newest `PackLauncher-<version>.zip` from the [releases page](https://github.com/9-7-8/LC_PackLauncher/releases), unzip it, and put `PackLauncher.exe` anywhere (your Desktop is fine).
   There's nothing to install: it uses .NET Framework 4.8, which is already part of Windows 10 and 11.
2. The first time you start it, Windows may show **"Windows protected your PC"** (SmartScreen).
   Click **More info → Run anyway**. See [Why Windows may warn you](#why-windows-may-warn-you).
3. Type the pack name you were given, for example `9-7-8/LC_PackLauncher/packs/all-our-mods`, and press **Install / Update**.
4. The first time, it shows every place the pack downloads from and every mod it will install.
   Read it and press **Install** (or Cancel).
5. Press **Play**. Steam starts Lethal Company with the pack's mods.

Each time you start the app, it checks the pack again. If something changed (a new mod, a newer release,
a removed mod), it shows the list of changes first. Then it downloads only what changed, and you can Play.

Your normal game is untouched: start Lethal Company from Steam as usual and it runs without mods.

**Open profile folder** shows where the mods are (`%APPDATA%\PackLauncher\profiles\<pack>`).
Mod settings are in `BepInEx\config` there. The app never overwrites a settings file you changed,
except when the pack's Thunderstore profile code changes (see below).

### Two modes

- **Full** (the default): the app keeps its own profile with every mod in the pack, and its **Play** button starts the game.
- **Lite**: you keep using r2modman, Thunderstore Mod Manager or Gale for the Thunderstore mods and to start the game.
  The app only adds the mods that aren't on Thunderstore (the pack's `github`, `url` and `nexus` sources) to a profile
  of your mod manager. See [Lite mode](#lite-mode).

### Nexus Mods: not for use yet (app not registered with Nexus Mods)

The Nexus source is in the app, but no pack uses it until the app is registered with Nexus Mods (see
[For Nexus Mods](#for-nexus-mods-pack-authors-and-maintainers)). What follows is how it will work.


If the pack has Nexus Mods mods, the app needs **your own Nexus API key**. Get it on nexusmods.com:
click your profile picture, then **Site preferences → API Keys → Personal API Key**. In the app, press **Nexus key...**
and paste it. The key is saved encrypted for your Windows account only (Windows DPAPI), is never written to a log,
and is only sent to `api.nexusmods.com`.

- **Premium members:** the app downloads Nexus mods by itself.
- **Free accounts:** Nexus only lets Premium members download through apps. For everyone else, the app shows the
  Nexus mods it needs. Press **Open page** for each one and click **"Mod Manager Download"** on the website. The website
  then hands the download to the app. For that, first press **Handle Nexus download links** once. This tells Windows to
  open Nexus `nxm://` links with this app. It writes one per-user registry entry (`HKEY_CURRENT_USER\Software\Classes\nxm`)
  and nothing else. If another manager (Vortex, Mod Organizer) handled those links before, the app remembers it,
  and **Undo** puts it back.

The Nexus source hasn't been run against the live Nexus API yet. Its tests use made-up answers in Nexus' documented format.

## The pack file (`pack.json`)

The pack name `owner/repo` means the file `pack.json` on the default branch of
`https://github.com/owner/repo`. You can also type:

- `owner/repo/path/to/file` for another file in that repo: `9-7-8/LC_PackLauncher/packs/all-our-mods` reads
  `packs/all-our-mods.json` (`.json` is added if you leave it out; version 0.1.0 needs it typed),
- a full `https://raw.githubusercontent.com/...` URL to a pack file (other websites are refused),
- a path to a `.json` file on your computer (handy for testing).

Example:

```json
{
  "name": "Friends Pack",
  "description": "What we play on Fridays",
  "sources": [
    { "type": "thunderstore-code", "code": "019e526e-fdb3-54bc-4738-504a7483c583" },
    { "type": "thunderstore", "mods": ["Evaisa-LethalLib-1.2.0", "AinaVT-LethalConfig"] },
    { "type": "github", "repos": ["9-7-8/LC_ColliderFix", "9-7-8/LC_CrewExpendable@v0.1.2"] },
    { "type": "url", "mods": [
      { "url": "https://github.com/9-7-8/LC_ColliderFix/releases/download/v0.1.0/ColliderFix-0.1.0.zip",
        "name": "9_7_8-ColliderFix", "version": "0.1.0",
        "sha256": "36b5343659a88bdfd94a95dd0901a2b4b21f0a6d983e59f19bb5d2f870098d61" }
    ] },
    { "type": "nexus", "mods": [ { "id": 123 }, { "id": 456, "file": 7890 } ] }
  ]
}
```

Our own packs are in this repo's [`packs/`](packs/) folder.

(The `url` example installs an older ColliderFix than the `github` source, and both have the same name, so the later
source, `url`, wins. A real pack wouldn't list a mod twice. The Nexus ids are placeholders.)

Source types:

| `type` | Fields | What it installs |
|---|---|---|
| `thunderstore-code` | `code`: an r2modman / Thunderstore Mod Manager profile code ("Export profile as code") | Every turned-on mod of that profile at its exact version, plus its settings files (`config/…`). The code is only downloaded, never created. Codes expire after a while: when you make a new one, put it in the pack. |
| `thunderstore` | `mods`: `Author-Mod-1.2.3` (that version) or `Author-Mod` (always the latest) | Those mods from thunderstore.io. |
| `github` | `repos`: `owner/repo` (latest release) or `owner/repo@tag` (that release) | The `.zip` attached to the release. "Latest" is GitHub's latest full release; if a repo only has pre-releases, the newest pre-release. When one repo holds several mods' releases (like LC_ModForks), use the tag form: each tag has its own zip. It must be a Thunderstore-format zip (`manifest.json` at the root, plugins in `BepInEx/plugins/…` or at the root). The dependencies in its `manifest.json` come from Thunderstore. The mod is named `<owner>-<name>`, with `-` in the owner turned into `_`. So `9-7-8` gives `9_7_8-ColliderFix`, the same name as on Thunderstore. |
| `url` | `mods`: objects with `url` (https, ending in `.zip` or `.dll`), `name` (`Author-Mod`), `version`, and optionally `sha256` | A direct download. With `sha256`, a file that doesn't match is refused. A Thunderstore-format zip gets its dependencies from Thunderstore. A plain BepInEx plugin zip is laid out as below. A `.dll` goes into `BepInEx/plugins/<name>/`. |
| `nexus` | `mods`: objects with `id` (the number in the mod's nexusmods.com/lethalcompany address) and optionally `file` (a file id; default: the newest file in the mod's MAIN files) | The file from Nexus Mods, through the official API. It must be a `.zip` or `.dll`; `.7z` and `.rar` are refused with a message. The mod is named `Nexus-<id>`. |

Plain zips (from `url` and `nexus`) are installed when the app can tell how they are laid out. It recognises a
`manifest.json`, a `BepInEx/` folder, a `plugins/` or `patchers/` folder, or DLLs at the top of the zip, or any of those
inside one wrapping folder. Anything else is reported, not guessed. So is a zip that contains BepInEx itself.

Rules:

- **Dependencies** of every mod are installed from Thunderstore. A mod that is only there as a dependency
  gets the highest version any installed mod asks for. A mod named in the pack keeps the version the pack gives.
- **Later sources win**: if the same mod is in two sources, the later one is used
  (for example, a GitHub release listed after a profile code replaces that mod's Thunderstore version).
- A mod turned off in a profile code is not installed.
- **Replacements**: a pack can say that one of its mods stands in for another, for forks that keep the original's plugin ID:

  ```json
  "replaces": { "no00ob-LCSoundTool": "9_7_8-LCSoundTool_v81_Fork" }
  ```

  Then a mod that depends on `no00ob-LCSoundTool` gets the fork, and the original isn't installed. This only applies
  while the fork is in the pack; otherwise the original is installed as usual (with a warning). The replacements are
  shown with the sources before the first install. Version 0.1.0 ignores this field and installs both (the fork's
  higher version still wins in BepInEx).
- **Other games' loader packs are never installed**: `bbepis-BepInExPack` and Risk of Rain 2's `RiskofThunder-RoR2BepInExPack`,
  `RiskofThunder-BepInEx_GUI` and `RiskofThunder-FixPluginTypesSerialization`. Some mods (cosmetics often) list them as
  dependencies by mistake; the game's own `BepInEx-BepInExPack` stands in for them, as if the pack had a `replaces`
  entry (since 0.2.2). A pack that names one of them itself, or has its own `replaces` entry for it, still gets that.
- An unknown `type` stops with "this version doesn't know it". That way new kinds of source can be added later
  without older copies doing something wrong. In the code, each source is a class implementing `ISource`, registered
  by its `type` in `PackParser.Types`.

## Pack view and editor

**View / edit pack...** (next to Open profile folder) opens the pack named in the Pack box, with the same name, URL
and local-file rules as Install / Update. With the box empty, it asks for a `.json` file. It resolves the pack the way
the dry run does (`check`): Thunderstore metadata and GitHub release zips go into the download cache so their
`manifest.json` can be read, and **nothing is installed** and no profile is touched.

What it shows, as a tree:

- One top-level line per source, in the pack's order: `1. Thunderstore (23 mods)`, `2. GitHub releases (14 mods)`,
  `Thunderstore profile code <code> (N mods)`, `Direct links`, `Nexus Mods`.
- Under each source, every mod it names, at the exact version the resolver picked, with what the pack says when the
  name doesn't: `(latest)` for an unpinned Thunderstore mod, `[owner/repo@tag]` or `[owner/repo, latest release]` for a
  GitHub release, the host for a direct link, the mod id for Nexus Mods.
- Under each mod, its dependencies, indented; under each dependency, its own dependencies, and so on. Each one is shown
  at the version the resolver installs for the whole pack, with `(asks for x)` when the mod asked for a different
  (lower) version, and `[in the pack]` when the pack names it itself. **A dependency that several mods need appears
  under each of them**, so the same mod can show up many times: that's expected.
- Replacements: a dependency on an original that the pack's `"replaces"` hands to a fork shows as
  `no00ob-LCSoundTool -> 9_7_8-LCSoundTool_v81_Fork 81.1.0 (replaces)`, with the fork's own dependencies under it.
  A last `Replacements` group lists every entry of `"replaces"`, and says so when the fork isn't in the pack.
- Marked lines: a mod a later source overrides (`not installed: a later source has ...`), a dependency already on the
  path above it (`cycle: already above`, not expanded again), a dependency that couldn't be resolved, and a source that
  failed (its error, then its entries unresolved). One failing source doesn't stop the rest of the tree.

Editing (each edit resolves the pack again and redraws the tree, keeping open branches open):

- **Add a mod**: `Author-Mod` (latest) or `Author-Mod-1.2.3` for Thunderstore; `owner/repo` (latest release) or
  `owner/repo@tag` for a GitHub release, such as our own repos (`9-7-8/LC_ColliderFix@v0.1.1`). A Thunderstore mod goes
  into the pack's `thunderstore` source (one is made after any profile codes if there is none); if it's already
  there, its version changes instead. A GitHub release goes into the `github` source (one is made at the end if there
  is none: later sources win). The same repo can be added with different tags (LC_ModForks holds several mods).
- **Remove** a mod, or a whole source (select its top line). A source left empty is removed, because the installer
  refuses empty lists.
- **Change version...** (or double-click): a Thunderstore version or a GitHub tag; empty means latest.
- **Name** and **Description** are edited in place.
- Direct links (`url`), Nexus Mods and profile codes are shown but edited in the `.json` file itself.
- **Save as...** writes the pack to a `.json` file on this computer. It refuses to save a pack the installer would
  refuse. Saving to GitHub isn't part of the app: push the file yourself.
- **Copy as text** copies the tree, indented with two spaces a level.

The file is kept as it was written: every field stays in its order, fields the app doesn't use (`"replaces"`, or
anything a newer version adds) are kept, and it's written back in the layout of this repo's packs (two-space indent,
one value per line, the file's own line ends and final line end). Loading and saving a pack without changes gives the
same bytes (a unit test checks this for every pack in `packs/` and `tests/`). Escapes like `é` are written as
the character itself.

How the tree is built (code): `Resolver.Resolve(..., keepGoing: true)` records which packages each source put
(`Resolution.BySource`) and each failing source's error (`Resolution.Errors`). `PackTree.Build` walks each mod's
`VersionInfo.Dependencies` (from Thunderstore's package metadata, or the `manifest.json` in a GitHub/url/Nexus zip),
looks each one up in the resolved package set (through `Resolver.Replacement` for `"replaces"`), and recurses with
the path so far as the cycle guard. It stops at 40,000 lines. `PackDocument` is the ordered JSON model with the edit
operations; `PackEditorForm` is the window. The test tool's `tree <pack>` prints the same tree as text.

## Lite mode

Choose **Lite** and pick one of your mod manager's profiles from the list. The app looks in these places:

- r2modman: `%APPDATA%\r2modmanPlus-local\LethalCompany\profiles`
- Thunderstore Mod Manager: `%APPDATA%\Thunderstore Mod Manager\DataFolder\LethalCompany\profiles`
- Gale: `%APPDATA%\com.kesomannen.gale\lethal-company\profiles`

If you moved your manager's data folder, use **Browse...** to pick the profile folder (the one that holds `BepInEx`).

In Lite mode:

- `thunderstore` and `thunderstore-code` sources are skipped: your mod manager installs those.
- The `github`, `url` and `nexus` mods go into `BepInEx\plugins\<Author-Mod>\` (and `patchers` / `config` if their zip
  has them), the same layout your manager uses (see [Where each file goes](#where-each-file-goes)).
- Their Thunderstore dependencies are not installed. If one is missing from the profile, the app says
  "install X in your mod manager".
- The app never overwrites your manager's files. If the profile already has that mod's folder, any of its files, or a
  plugin DLL with the same file name, that mod is skipped with a warning. (The check is by file name, not by
  plugin GUID.)
- Every file the app places is listed, with its SHA-256, in `BepInEx\packlauncher-installed.json` in the profile.
  Updates and **Remove our mods from this profile** touch only those files. A file you changed since is left alone.
- There's no Play button: start the game from your mod manager as usual.
- The app doesn't edit your manager's own files (`mods.yml`, Gale's database). So **these mods don't show in your
  manager's mod list**, and the manager can't update or remove them. Use this app for that.

Does your mod manager delete the added mods? From reading r2modman's and Gale's source code (December 2026):

- **No** when you launch, install, update, disable or uninstall other mods. Both managers only touch a mod's own
  `Author-Name` folder. The one exception: if a Thunderstore mod with the *same* `Author-Name` is installed, it would
  replace that folder.
- **Yes** when r2modman imports a profile code with "update existing profile". It rebuilds the whole profile folder.
  Press Install / Update in this app afterwards.
- **Partly** with Gale's profile sync, or importing into an existing profile without "merge". Gale deletes settings-type
  files (`.cfg`, `.txt`, `.json`, `.yml`, `.ini`) it didn't import, which includes some files of the added mods.
  DLLs stay. Press Install / Update again afterwards.
- Exporting a profile (code or file) from your manager doesn't include the added mods' DLLs.

## Where each file goes

Exactly where Thunderstore Mod Manager and r2modman put it (since 0.2.1). `src/PackLauncher/Core/ManagerLayout.cs` is a
port of r2modman's install rules for Lethal Company (`InstallRulePluginInstaller` with the `installRules` of its
`ecosystem.json`, and `BepInExInstaller`):

- Files go by extension: `.mm.dll` to `BepInEx/monomod/<Author-Mod>/`, everything else to `BepInEx/plugins/<Author-Mod>/`,
  with only their file name. A file inside a folder that isn't a BepInEx folder is flattened
  (`FSharp.Core/FSharp.Core.dll` lands in `BepInEx/plugins/<Author-Mod>/FSharp.Core.dll`).
- A folder named `plugins`, `core`, `patchers`, `monomod` or `config` (any case, at any depth) is copied with its
  subfolders into `BepInEx/<that kind>/<Author-Mod>/` (`config` straight into `BepInEx/config/`).
- When two files land on the same path, the later one wins (the manager copies in folder order and overwrites).
- BepInExPack: its `BepInExPack/` folder goes to the profile root, without its manifest, readme and icon.
- A zip that isn't Thunderstore-format (a direct link, Nexus) is checked first (it must have a manifest, a BepInEx or
  plugins folder, or DLLs at its top, maybe inside one wrapping folder, which is stripped), then laid out the same way.

Before 0.2.1 the app kept folders the manager flattens. One mod broke from that: Mirage hung the game at the splash
screen when its `FSharp.Core.dll` sat in a subfolder. A profile installed by an older version has every package
installed again once, on the next Install / Update (the confirmation lists them as "again").

Checked file for file (paths and SHA-256) against a profile Thunderstore Mod Manager made, for the whole
`packs/friends-2026-12-04` pack.

## How it launches the game (Full mode)

The same way r2modman does:

1. The pack's mods are in the app's own profile folder, in r2modman's layout
   (`BepInEx/plugins/<Author-Mod>/…`, `BepInEx/patchers/…`, `BepInEx/core/…`, `BepInEx/config/…`, plus `mods.yml`).
   BepInExPack's loader files sit at the profile's root. See [Where each file goes](#where-each-file-goes).
2. **Play** copies BepInEx's three doorstop files from the profile into the game folder, but only if they are
   missing or different. Apart from Lite mode's mod files, these are the **only** files the app ever writes outside
   `%APPDATA%\PackLauncher`:
   - `winhttp.dll`: Unity Doorstop, the small loader Windows loads with the game. It is what starts BepInEx.
   - `doorstop_config.ini`: its settings.
   - `.doorstop_version`: a text file with its version number.

   Doorstop has to sit next to `Lethal Company.exe` to work, which is why these are needed. r2modman and Thunderstore
   Mod Manager copy the same three files there and leave them. Without the launch options below, they do nothing:
   their own settings point at a `BepInEx` folder the game folder doesn't have, so the game starts without mods.
   If a different version was there first, it is backed up once to `%APPDATA%\PackLauncher\game-folder-backup`.
3. It runs `steam.exe -applaunch 1966720 --doorstop-enabled true --doorstop-target-assembly "<profile>\BepInEx\core\BepInEx.Preloader.dll"`,
   so BepInEx loads from the profile, not from the game folder.

Steam and the game folder are found through the registry (read only) and Steam's library list.
Play refuses to start a second copy if Lethal Company is already running.

## What it does and doesn't do

Does:

- Connects only over https, and only to these hosts:
  - `thunderstore.io` and its download servers (`gcdn`/`ccdn`/`cdn.thunderstore.io`)
  - `api.github.com`, `github.com`, and `objects.githubusercontent.com` / `release-assets.githubusercontent.com` (where GitHub keeps release files)
  - `raw.githubusercontent.com` (the pack file)
  - for Nexus mods: `api.nexusmods.com` and Nexus' download servers (`*.nexus-cdn.com`, `*.nexusmods.com`)
  - for `url` mods: the host written in the pack for that mod

  Every redirect is checked against the same list. The app identifies itself as
  `PackLauncher/<version> (Lethal Company modpack installer)`; to Nexus it also sends the `Application-Name` and
  `Application-Version` headers Nexus asks for.
- Downloads only what the pack lists, plus their Thunderstore dependencies, and only `.zip` and `.dll` files.
- Writes only:
  - inside `%APPDATA%\PackLauncher` (profiles, download cache, logs, settings, the encrypted Nexus key)
  - the three doorstop files above
  - in Lite mode, the mod files and the ledger inside the profile you picked
  - in the pack view, the pack `.json` file you choose with **Save as...**
  - if you press "Handle Nexus download links", one per-user registry entry (`HKEY_CURRENT_USER\Software\Classes\nxm`, removed by Undo)
- Never writes a program or script to disk. If a mod's zip contains `.exe`, `.bat`, `.cmd`, `.ps1`, `.vbs`, `.js`, `.msi`,
  `.lnk` or similar files, they are skipped (mods only need DLLs and data).
- Shows every source before the first install, and again whenever the pack's list of sources changes.
- Checks every zip before writing anything. Any path with `..`, a drive letter or an absolute path stops the install.
- Keeps a download cache by package and version (`%APPDATA%\PackLauncher\cache`), so nothing is downloaded twice.
- Remembers GitHub release lookups (10 minutes for "latest", 12 hours for a pinned tag). After that, it asks GitHub
  "has it changed?". Without an account, GitHub allows 60 lookups an hour per internet connection. If that runs out,
  the app says until when, and uses the last answer it has if there is one. Nexus limits requests per account per
  hour and per day; if that runs out, the app says so.
- Writes a log: `%APPDATA%\PackLauncher\profiles\<pack>.log` (Full) or `%APPDATA%\PackLauncher\lite-logs\<profile>.log` (Lite).
  BepInEx writes its own `LogOutput.log` inside the profile.

Doesn't:

- Run anything it downloaded. Mods only run inside the game, which BepInEx loads. Mods are code: only use packs from people you trust.
- Start any program except Steam (`steam.exe -applaunch 1966720 …`). "Open profile folder" and Nexus' "Open page" ask Windows to show a folder or a nexusmods.com page.
- Use PowerShell or cmd, write anything else to the registry, add scheduled tasks or autostart entries, or touch the Windows or Program Files folders (apart from the doorstop files in the game folder, if Steam is installed there).
- Ask for administrator rights.
- Upload anything, make Thunderstore profile codes, or need a Thunderstore or GitHub account.
- Change your normal game, or (in Full mode) your other mod managers' profiles.
- Let you pick mods yourself: the pack decides. To start fresh, delete the profile folder. (The pack view can edit
  a pack and save it as a file, but installs only ever follow the pack in the Pack box.)
- Support other games, or Linux / Mac.

## Why Windows may warn you

- **The app is not signed.** Signing needs a paid certificate. Windows SmartScreen warns about unsigned
  programs it hasn't seen often: "Windows protected your PC". Click **More info**, check the name says
  `PackLauncher.exe`, then **Run anyway**.
- **It is new**, so it has no reputation yet with Windows or antivirus programs. Some antivirus programs
  are suspicious of any new program that downloads files, which is what a mod manager does.
- **Check that you have the real file.** Compare its SHA-256 with the one published with the release
  (the `.sha256` files next to the zip, also listed in the release notes). In PowerShell:

  ```
  Get-FileHash .\PackLauncher.exe -Algorithm SHA256
  ```

  Or in Command Prompt: `certutil -hashfile PackLauncher.exe SHA256`.
- **The source code is public** on GitHub. The exe is a plain .NET program (not packed or obfuscated),
  so anyone can read the code, build it themselves, and get the same file (the build is deterministic).

## For Nexus Mods (pack authors and maintainers)

Nexus Mods' API rules (their "API Acceptable Use Policy") allow personal API keys for testing and personal use.
An app given to other people must be **registered with Nexus Mods**: contact their support team with a test build,
the app's name, a short description and a logo. Nexus then gives the app an id for "Sign in with Nexus Mods" (SSO).
That registration is done by the app's owner, by hand. Until it is done, the Nexus source should only be used by its
author for testing. Once registered, SSO can replace pasting the key. The rules also forbid storing users' keys on a
server (this app keeps it on the user's own PC only) and using a key without the user's action.

## Building

Needs the .NET SDK (8 or later; it builds for .NET Framework 4.8).

```
dotnet build src/PackLauncher/PackLauncher.csproj -c Release
```

The exe is `src/PackLauncher/bin/Release/net48/PackLauncher.exe`: a single plain .NET exe (no packer, no
obfuscation, no embedded DLLs). Everything it uses is part of .NET Framework 4.8. The build refuses to run without
the icon, the app manifest and the version details.

`python -I tools/make-release.py` builds it and makes `release/PackLauncher-<version>.zip` (exe, README, LICENSE;
no debug symbols), plus `.sha256` files for the zip and the exe. `tools/make-icon.py` draws the icon.

Tests (a separate console tool; none of it goes into the exe):

```
dotnet build tests/PackLauncher.Tests/PackLauncher.Tests.csproj
T=tests/PackLauncher.Tests/bin/Debug/net48/PackLauncher.Tests.exe
$T unit                                   # parsers, YAML, zip safety, layouts, releases, replacements, Nexus (mocked), nxm links, Lite ledger, pack tree, pack editor
$T check packs/*.json                     # dry run: resolves every mod to an exact version, installs nothing
$T tree packs/all-our-mods.json           # the pack view's dependency tree as text (installs nothing)
$T install tests/test-pack.json           # a real install, then checks it is up to date
$T install tests/test-pack-url.json       # the url source, checked by SHA-256
$T code <profile code>                    # downloads and reads a profile code
$T play tests/test-pack.json              # the Play button's code; prints the game's PID
$T lite tests/test-pack.json <profile>    # Lite install into a (test!) mod manager profile
$T lite-remove <profile>                  # Lite "Remove our mods"
```

Set `PACKLAUNCHER_HOME` to a folder to use it instead of `%APPDATA%\PackLauncher`.

## Renaming

The name is set in two places: the constants in `src/PackLauncher/AppInfo.cs` (`Name`, `FolderName`)
and `AssemblyName` / `Product` / `AssemblyTitle` in `src/PackLauncher/PackLauncher.csproj`. `FolderName` is the
`%APPDATA%` folder, so change it before friends start using the app.

## Changes

- **0.2.2**: other games' loader packs (`bbepis-BepInExPack`, the `RiskofThunder` packs) are left out whichever mod
  lists them as a dependency; `BepInEx-BepInExPack` stands in for them.
- **0.2.0** (not released yet): **View / edit pack...**, a pack view and editor (see
  [Pack view and editor](#pack-view-and-editor)): every mod by source with its dependencies indented under it,
  replacements shown, and adding, removing and re-versioning Thunderstore mods and GitHub releases, editing the name and
  description, and saving the pack as a `.json` file. Installs and Play are unchanged.
- **0.1.1**: packs in a folder of a repo (`owner/repo/packs/friends`), `"replaces"` for forks, repos with only
  pre-releases.
- **0.1.0**: first pre-release.
