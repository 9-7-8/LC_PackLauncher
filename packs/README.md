# Packs

Pack files for [Pack Launcher](../README.md), for our own Lethal Company mods. To use one, type its name in Pack Launcher:
`9-7-8/LC_PackLauncher/packs/<file name without .json>`, then press **Install / Update** and **Play**.
(Pack Launcher 0.1.0 needs the `.json` at the end; 0.1.1 and later add it.)

Every version is exact: Thunderstore mods and their dependencies are pinned, and our mods come from a tagged GitHub
release. So everyone who installs a pack gets the same files. None of these packs use Nexus Mods.

| Pack | What it's for |
|---|---|
| `all-our-mods` | Every mod and fork we make, together, plus one popular mod that needs each fork's original (to check the forks stand in for them). For two-player sessions with everything at once. |
| `test-<mod>` | One per mod: that mod, the partner mods its two-player test needs, and their dependencies. Each mod's `test-logs/HOW-TO-TEST.html` says how to play the test. |

Forks keep their original's plugin ID and have a higher version, so BepInEx loads the fork. Packs that contain a fork
list it under `replaces`, so mods that depend on the original get the fork instead and the original isn't installed.

Both LethalExpansion forks are in `all-our-mods`. With both installed, the Core fork takes over and switches the full
LethalExpansion off, the same as the originals did.

## Changing a pack

- Pin everything: `Author-Mod-1.2.3` for Thunderstore, `owner/repo@tag` for GitHub. Forks in LC_ModForks need the tag
  form, because that repo holds several mods' releases.
- Leave out test plugins (smoke tests, probes).
- Check it before pushing, with the test tool's dry run (it resolves every mod and installs nothing):
  `PackLauncher.Tests.exe check packs/<name>.json`
