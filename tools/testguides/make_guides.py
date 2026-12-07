# Writes test-logs/HOW-TO-TEST.html in each mod's repo from mods.py and the dry-run output (check2.txt).
import html, os, re, sys
here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, here)
from mods import MODS, REPLACES

CLAUDE = os.path.abspath(os.path.join(here, "..", "..", ".."))
VERSION = "0.1.1"
RELEASE = f"https://github.com/9-7-8/LC_PackLauncher/releases/tag/v{VERSION}"
ZIP_SHA = "d27e4042beb485789312f795ff3f7c01361638b48455c371fe062f5e82494011"
EXE_SHA = "3b1f6b4abf6a20b135c450476d488768ae08330c1b257f87e89fd73ed77a1be6"
# The upload page address is private (tailnet): set TESTGUIDE_UPLOAD_URL when generating guides.
UPLOAD = os.environ.get("TESTGUIDE_UPLOAD_URL", "<upload page address, ask the mod author>")

# resolved packages per pack, from the dry run
resolved = {}
cur = None
for line in open(os.path.join(here, "check2.txt"), encoding="utf-8", errors="replace"):
    if line.startswith("==== "):
        cur = os.path.basename(line[5:].strip())[:-5]; resolved[cur] = []
    else:
        m = re.match(r"\s+(\S+) (\S+)\s+\[(.*)\]", line)
        if m and cur: resolved[cur].append((m.group(1), m.group(2), m.group(3)))

CSS = open(os.path.join(here, "theme-base.css"), encoding="utf-8").read()

PAGE_CSS = """
/* page */
main{max-width:760px;margin:0 auto;padding:24px 16px 60px}
p.sub{color:var(--text-dim);margin:0 0 18px}
section{margin-top:30px}
h2{font-weight:300;font-size:1.1rem;letter-spacing:.06em;text-transform:uppercase;color:var(--neon);margin:0 0 10px;padding-bottom:6px;border-bottom:1px solid var(--line)}
h3{font-weight:400;font-size:.95rem;letter-spacing:.04em;color:var(--text);margin:18px 0 6px}
code{font-family:var(--mono);font-size:.9em;background:var(--sunken);border:1px solid var(--line-soft);padding:0 .3em;word-break:break-all}
.name{display:block;font-family:var(--mono);font-size:1.05rem;color:var(--neon);text-shadow:var(--text-glow);background:var(--sunken);border:1px solid var(--line);padding:.6rem .7rem;margin:8px 0;word-break:break-all;user-select:all}
.hash{font-family:var(--mono);font-size:12px;color:var(--text-dim);word-break:break-all}
ol,ul{padding-left:1.3rem}
li{margin:.35rem 0}
.who{display:inline-block;min-width:4.2em;font-size:12px;letter-spacing:.05em;text-transform:uppercase;border:1px solid var(--line);padding:0 6px;margin-right:6px;color:var(--text-dim)}
.who.host{color:var(--neon);border-color:var(--neon)}
.who.client{color:var(--text);border-color:var(--text-dim);border-style:dashed}
.note{border-left:2px solid var(--neon);padding-left:.6rem;color:var(--text-dim);font-size:14px}
.warn{border-left:2px solid #e0b46c;padding-left:.6rem;font-size:14px}
table{border-collapse:collapse;width:100%;font-size:13px;margin:8px 0}
th,td{text-align:left;padding:.35rem .5rem;border-bottom:1px solid var(--line-soft);vertical-align:top}
th{font-weight:400;color:var(--text-dim);letter-spacing:.04em;border-bottom:1px solid var(--line)}
td.v{font-family:var(--mono);white-space:nowrap}
.scroll{overflow-x:auto}
details{margin:8px 0}
summary{cursor:pointer;color:var(--text-dim)}
footer{margin-top:40px;color:var(--text-faint);font-size:12px}
@media (max-width:520px){body{font-size:16px}th:nth-child(3),td:nth-child(3){display:none}}
"""

def e(s): return html.escape(s, quote=True)

def gh_link(repo_tag):
    repo, tag = repo_tag.split("@")
    return f"https://github.com/{repo}/releases/tag/{tag}"

def rows(m):
    """(mod, version, where, link) for every package the pack installs."""
    out = []
    res = resolved.get(m["pack"])
    if res:
        for key, ver, src in res:
            if src.startswith("github"):
                repo = src.split()[1]
                match = [r for r in m["gh"] if r.startswith(repo + "@") and (repo != "9-7-8/LC_ModForks" or r.split("@")[1].rsplit("-v", 1)[0] == key.split("-", 1)[1])]
                link = gh_link(match[0]) if match else f"https://github.com/{repo}/releases"
                out.append((key, ver, "GitHub release (Import local mod)", link))
            else:
                ns, name = key.split("-", 1)
                out.append((key, ver, "Thunderstore", f"https://thunderstore.io/c/lethal-company/p/{ns}/{name}/"))
    else:  # pack can't be resolved yet: list what it names
        for t in m["ts"]:
            ns, name, ver = t.split("-", 2) if t.count("-") >= 2 else (t, "", "")
            out.append((f"{ns}-{name}", ver, "Thunderstore", f"https://thunderstore.io/c/lethal-company/p/{ns}/{name}/"))
        for r in m["gh"]:
            tag = r.split("@")[1]
            out.append(("9_7_8-" + tag.rsplit("-v", 1)[0], tag.rsplit("-v", 1)[1], "GitHub release (Import local mod)", gh_link(r)))
    # ours first, then alphabetical
    out.sort(key=lambda x: (0 if x[0].startswith("9_7_8-") else 1, x[0].lower()))
    return out

def page(m):
    packname = f"9-7-8/LC_PackLauncher/packs/{m['pack']}"
    reps = {o: f for o, f in REPLACES.items() if any(f.split("-", 1)[1] in r for r in m["gh"])}
    tbl = "\n".join(
        f'<tr><td><a href="{e(link)}">{e(key)}</a></td><td class="v">{e(ver)}</td><td>{e(where)}</td></tr>'
        for key, ver, where, link in rows(m))
    steps = "\n".join(
        f'<li><span class="who {who.lower() if who != "Both" else ""}">{who}</span>{text}</li>' for who, text in m["steps"])
    setup = "".join(f"<li>{s}</li>" for s in m["setup"])
    extra = "".join(f"<li>{s}</li>" for s in m["extra"])
    pending = "" if m["pack"] in resolved and resolved[m["pack"]] else (
        '<p class="warn">This pack isn\'t ready yet: its mod hasn\'t been released on GitHub. '
        'Ask before you start; the list below is what it will install.</p>')
    repl = ""
    if reps:
        repl = ('<p class="note">Some mods in this pack ask for an original mod that our fork replaces. Pack Launcher installs only the fork. '
                'In r2modman the original gets installed too; that\'s fine, the game loads the fork.</p>')
    return f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>How to test {e(m['title'])} with two players</title>
<style>
{CSS}
{PAGE_CSS}
</style>
</head>
<body>
<main>
<h1>How to test {e(m['title'])}</h1>
<p class="sub">A two-player session: one of you hosts, the other joins. About {m['minutes']} minutes.</p>

<section>
<h2>1. What this mod does</h2>
<p>{m['what'][0]}</p>
<p>{m['what'][1]}</p>
</section>

<section>
<h2>2. Install</h2>
<p>Both players install the same mods. The easy way is Pack Launcher, a small mod manager that installs this exact set in one go.
It keeps its mods separate, so your normal game and your other mod profiles aren't touched.</p>
<ol>
<li>Download <b>PackLauncher-{VERSION}.zip</b> from <a href="{RELEASE}">its GitHub release page</a> (under Assets). Unzip it and put <code>PackLauncher.exe</code> anywhere, for example your Desktop.</li>
<li>Start it. Windows may say <b>"Windows protected your PC"</b>, because the app is new and not signed. Click <b>More info</b>, check it says <code>PackLauncher.exe</code>, then <b>Run anyway</b>.
<details><summary>Check you have the real file (optional)</summary>
<p>In PowerShell: <code>Get-FileHash .\\PackLauncher.exe -Algorithm SHA256</code>. It should match:</p>
<p class="hash">PackLauncher.exe: {EXE_SHA}<br>PackLauncher-{VERSION}.zip: {ZIP_SHA}</p>
</details></li>
<li>Type this pack name in the box:
<span class="name">{packname}</span></li>
<li>Press <b>Install / Update</b>. The first time, it lists every place it downloads from and every mod: press <b>Install</b>.</li>
<li>Press <b>Play</b>. Steam starts Lethal Company with these mods.</li>
</ol>
{pending}
<h3>The mods in this pack</h3>
<p>To check what you have, or to set it up by hand in r2modman instead: make a new profile and install each mod at exactly this version.
Thunderstore mods: search for them in r2modman. GitHub releases: download the <code>.zip</code> from the link, then in r2modman use <b>Settings → Import local mod</b>.</p>
{repl}
<div class="scroll"><table>
<tr><th>Mod</th><th>Version</th><th>From</th></tr>
{tbl}
</table></div>
</section>

<section>
<h2>3. Who does what</h2>
<p>Decide who is the <b>Host</b> (makes the lobby) and who is the <b>Client</b> (joins it). Use a new save slot. Invite each other through Steam as usual.</p>
<h3>Before you start</h3>
<ul>{setup}</ul>
<h3>Steps</h3>
<ol>
{steps}
</ol>
{"<h3>Also worth a try</h3><ul>" + extra + "</ul>" if extra else ""}
<p class="note"><b>It worked if:</b> {m['passes']}</p>
</section>

<section>
<h2>4. After playing</h2>
<p>Close the game. Each player then finds their own log file, <code>LogOutput.log</code>:</p>
<ul>
<li><b>Pack Launcher:</b> press <b>Open profile folder</b>, then open <code>BepInEx</code>. The file is <code>LogOutput.log</code>.</li>
<li><b>r2modman:</b> <b>Settings → Browse profile folder</b>, then <code>BepInEx</code> → <code>LogOutput.log</code>.</li>
</ul>
<p class="warn"><b>Copy it somewhere (your Desktop) before you start the game again.</b> The game writes a new one every time it starts, and the old one is gone.</p>
</section>

<section>
<h2>5. Send it</h2>
<ol>
<li>Open <a href="{UPLOAD}">{UPLOAD}</a>. It only works on our Tailscale network, so have Tailscale on.</li>
<li>Pick the mod (<b>{e(m['title'])}</b>), and pick <b>Host</b> or <b>Client</b>.</li>
<li>Add a nickname and your notes: what you did and what you saw.</li>
<li>Attach your <code>LogOutput.log</code> and send.</li>
</ol>
<p class="note">Logs are cleaned of names, Steam IDs and IP addresses, then published in this folder on GitHub.
Your nickname is never published.</p>
</section>

<section>
<h2>6. Something broke?</h2>
<p>Write what happened in the notes: what you did, and what each of you saw. A screenshot helps. Small bugs are fine, keep playing.
Stop only if the game crashes or gets stuck, and send the log anyway.</p>
</section>

<footer>Test steps from the two-player test plan. Pack: <code>{packname}</code>.</footer>
</main>
</body>
</html>
"""

for m in MODS:
    d = os.path.join(CLAUDE, m["dir"], m["logs"])
    os.makedirs(d, exist_ok=True)
    with open(os.path.join(d, "HOW-TO-TEST.html"), "w", encoding="utf-8", newline="\n") as f:
        f.write(page(m))
    print("wrote", os.path.join(m["dir"], m["logs"], "HOW-TO-TEST.html"))
