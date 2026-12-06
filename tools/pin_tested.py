"""Pins every Thunderstore package of a pack to the version in the profile the pack was tested in.

    python -I tools/pin_tested.py <pack.json> <tested profile's mods.yml> [--check]

Without pins, the resolver installs a dependency at the highest version any mod asks for, which can be much older
than the one the pack was tested with. This adds every package of the tested profile that the pack's first
"thunderstore" source doesn't name yet (dependencies, pinned as Author-Name-version) and sets every pin there to the
tested version. Packages a "replaces" entry swaps for a fork are left out. --check changes nothing and exits 1 if
anything isn't pinned to the tested version. Python 3.9+, standard library only."""
import json, re, sys

PIN = re.compile(r"^(?P<key>[A-Za-z0-9_.]+-[A-Za-z0-9_.]+?)(?:-(?P<ver>\d+\.\d+\.\d+))?$")


def read_mods_yml(path):
    mods, name, ver = {}, None, {}
    for line in open(path, encoding="utf-8-sig"):
        line = line.rstrip("\r\n")
        if line.startswith("- "):
            if name:
                mods[name] = ver
            name, ver = None, {}
            line = "  " + line[2:]
        m = re.match(r"^  name: (.+)$", line)
        if m:
            name = m.group(1).strip().strip('"').strip("'")
        m = re.match(r"^    (major|minor|patch): (\d+)$", line)
        if m:
            ver[m.group(1)] = m.group(2)
    if name:
        mods[name] = ver
    return {k: f"{v.get('major', '0')}.{v.get('minor', '0')}.{v.get('patch', '0')}" for k, v in mods.items()}


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    check = "--check" in sys.argv
    if len(args) != 2:
        print(__doc__)
        return 2
    pack_path, yml = args
    text = open(pack_path, encoding="utf-8").read()
    pack = json.loads(text)
    tested = read_mods_yml(yml)
    replaced = set(k.lower() for k in (pack.get("replaces") or {}))
    ts = next(s for s in pack["sources"] if s["type"] == "thunderstore")
    named = {}
    for i, entry in enumerate(ts["mods"]):
        m = PIN.match(entry)
        if not m:
            print("can't read pin:", entry)
            return 2
        named[m.group("key").lower()] = (i, m.group("key"), m.group("ver"))
    changes = []
    for key, ver in tested.items():
        if key.lower() in replaced:
            continue
        if key.lower() in named:
            i, k, v = named[key.lower()]
            if v != ver:
                changes.append(f"pin {k} {v or '(any)'} -> {ver}")
                ts["mods"][i] = f"{k}-{ver}"
        else:
            changes.append(f"add {key}-{ver} (a dependency, pinned to the tested version)")
            ts["mods"].append(f"{key}-{ver}")
    not_tested = [named[k][1] for k in named if k not in {t.lower() for t in tested}]
    for c in changes:
        print(" ", c)
    for k in not_tested:
        print("  in the pack but not in the tested profile:", k)
    print(f"{len(changes)} change(s); {len(tested)} packages in the tested profile, {len(ts['mods'])} pinned in the pack.")
    if check:
        return 0 if not changes and not not_tested else 1
    if changes:
        open(pack_path, "w", encoding="utf-8", newline="\n").write(json.dumps(pack, indent=2, ensure_ascii=False) + "\n")
    return 0 if not not_tested else 1


if __name__ == "__main__":
    sys.exit(main())
