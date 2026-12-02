"""python -I tools/make-release.py
Builds the Release exe and makes release/PackLauncher-<version>.zip (exe, README, LICENSE; no debug symbols)
plus release/PackLauncher-<version>.zip.sha256 and PackLauncher.exe.sha256.
The zip is deterministic: fixed file dates and order, so the same build gives the same zip."""
import hashlib, os, re, subprocess, sys, zipfile

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
PROJ = os.path.join(ROOT, "src", "PackLauncher", "PackLauncher.csproj")
version = re.search(r"<Version>([^<]+)</Version>", open(PROJ, encoding="utf-8").read()).group(1)
name = re.search(r"<AssemblyName>([^<]+)</AssemblyName>", open(PROJ, encoding="utf-8").read()).group(1)

r = subprocess.run(["dotnet", "build", PROJ, "-c", "Release", "-nologo"], capture_output=True, text=True)
print(r.stdout[-600:])
if r.returncode != 0 or re.search(r"[1-9]\d* Warning\(s\)", r.stdout):
    sys.exit("build failed or had warnings")

out = os.path.join(ROOT, "src", "PackLauncher", "bin", "Release", "net48")
exe = os.path.join(out, name + ".exe")
pdbs = [f for f in os.listdir(out) if f.endswith(".pdb")]
if pdbs: sys.exit(f"debug symbols in the release output: {pdbs}")
# No personal names in the exe: the Windows user name, plus any words in tools/private-words.txt (gitignored, one per line).
data = open(exe, "rb").read().lower()
words = {os.environ.get("USERNAME", "").lower()}
pw = os.path.join(ROOT, "tools", "private-words.txt")
if os.path.exists(pw): words |= {w.strip().lower() for w in open(pw, encoding="utf-8") if w.strip()}
for word in filter(None, words):
    if word.encode() in data or word.encode("utf-16-le") in data: sys.exit("a personal name is inside the exe")

rel = os.path.join(ROOT, "release")
os.makedirs(rel, exist_ok=True)
zpath = os.path.join(rel, f"{name}-{version}.zip")
files = [(exe, name + ".exe"), (os.path.join(ROOT, "README.md"), "README.md"), (os.path.join(ROOT, "LICENSE"), "LICENSE")]
with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED) as z:
    for src, arc in files:
        info = zipfile.ZipInfo(arc, date_time=(2026, 1, 1, 0, 0, 0))
        info.compress_type = zipfile.ZIP_DEFLATED
        info.external_attr = 0o644 << 16
        z.writestr(info, open(src, "rb").read())

def sha(p): return hashlib.sha256(open(p, "rb").read()).hexdigest()
for p in (zpath, exe):
    line = f"{sha(p)}  {os.path.basename(p)}\n"
    open(os.path.join(rel, os.path.basename(p) + ".sha256"), "w", newline="\n").write(line)
    print(line.strip(), os.path.getsize(p), "bytes")
