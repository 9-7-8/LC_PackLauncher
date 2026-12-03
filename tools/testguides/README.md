# Test guides

Writes each mod's `test-logs/HOW-TO-TEST.html` (in that mod's own repo) and the test packs in `packs/`.

1. Edit `mods.py` (one entry per mod: its pack, versions, steps).
2. `python -I tools/testguides/make_packs.py` writes `packs/test-*.json`.
3. Dry run: `tests/PackLauncher.Tests/bin/Debug/net48/PackLauncher.Tests.exe check packs/test-*.json > tools/testguides/check2.txt`
   (`check.txt` is the first run, whose found dependencies `make_packs.py` pins).
4. `python -I tools/testguides/make_guides.py`, then `add_links.py`, write the guides into the mods' folders next to this repo.

The pages use `theme-base.css` (GPL-3.0, header kept).
