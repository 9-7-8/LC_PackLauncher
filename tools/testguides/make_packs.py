import json, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mods import MODS, REPLACES

# dependencies found by the check (check.txt), pinned into each pack at the version it resolved to
pinned = {}
chk = os.path.join(os.path.dirname(os.path.abspath(__file__)), "check.txt")
if os.path.exists(chk):
    cur = None
    for line in open(chk, encoding="utf-8", errors="replace"):
        if line.startswith("==== "): cur = os.path.basename(line[5:].strip())[:-5]; pinned.setdefault(cur, [])
        elif "[dependency]" in line and cur:
            k, v = line.split()[:2]; pinned[cur].append(f"{k}-{v}")
out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "packs")
for m in MODS:
    d = {
        "name": "Test: " + m["title"],
        "description": f"Two-player test session for {m['title']}: the mod, its partner mods and their dependencies, at exact versions.",
        "sources": [
            {"type": "thunderstore", "mods": m["ts"] + [x for x in pinned.get(m["pack"], []) if x not in m["ts"]]},
            {"type": "github", "repos": m["gh"]},
        ],
    }
    forks = {r.split("@")[1].rsplit("-v", 1)[0] for r in m["gh"] if "@" in r}
    rep = {o: f for o, f in REPLACES.items() if f.split("-", 1)[1] in forks}
    if rep: d["replaces"] = rep
    with open(os.path.join(out, m["pack"] + ".json"), "w", newline="\n", encoding="utf-8") as f:
        f.write(json.dumps(d, indent=2, ensure_ascii=False) + "\n")
    print("wrote", m["pack"])
