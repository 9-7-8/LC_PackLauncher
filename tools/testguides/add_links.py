# Adds a "How to test" link to each mod's README Testing section and to test-logs/README.md (made if missing).
import os, sys
here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, here)
from mods import MODS

CLAUDE = os.path.abspath(os.path.join(here, "..", "..", ".."))
MARK = "HOW-TO-TEST.html"

for m in MODS:
    logs = os.path.join(CLAUDE, m["dir"], m["logs"])
    moddir = os.path.dirname(logs)
    # README Testing section
    readme = os.path.join(moddir, "README.md")
    text = open(readme, encoding="utf-8").read()
    nl = "\r\n" if "\r\n" in text else "\n"
    if MARK not in text:
        line = (f"**Help test it with two players:** [how to test]({os.path.basename(logs)}/HOW-TO-TEST.html) "
                f"(download it and open it in a browser) gives the mods to install, who does what, and where to send the logs.")
        for head in ("## Testing", "## Our automated checks"):
            i = text.find(nl + head + nl)
            if i >= 0:
                j = i + len(nl + head + nl)
                rest = text[j:]
                text = text[:j] + (nl + line + nl + rest if rest.startswith(nl) else line + nl + nl + rest)
                break
        else:
            print("NO TESTING SECTION:", readme); continue
        open(readme, "w", encoding="utf-8", newline="").write(text)
        print("linked", readme)
    # test-logs/README.md
    tl = os.path.join(logs, "README.md")
    link = "**How to test:** [HOW-TO-TEST.html](HOW-TO-TEST.html) (download it and open it in a browser)."
    if not os.path.exists(tl):
        open(tl, "w", encoding="utf-8", newline="\n").write(
            f"# Test logs: {m['title']}\n\n{link}\n\n"
            "Logs from test sessions, one folder per session: `<date>-human-2player/` for people playing,\n"
            "`<date>-automated-2client-lan/` for our automated runs. Names, Steam IDs and IP addresses are removed before they're published.\n")
        print("made", tl)
    else:
        t = open(tl, encoding="utf-8").read()
        if MARK not in t:
            lines = t.split("\n")
            k = 1 if lines and lines[0].startswith("# ") else 0
            lines[k:k] = ["", link] if k else [link, ""]
            open(tl, "w", encoding="utf-8", newline="").write("\n".join(lines))
            print("linked", tl)
