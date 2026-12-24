"""Kills the installer at random moments, then checks that installing again finishes and uninstalling
gives every original file back. Usage: killtest.py <work folder> <latest url> <cache> <rounds> <seed>"""
import hashlib, json, os, random, subprocess, sys, time
from pathlib import Path
W, URL, CACHE, N, SEED = Path(sys.argv[1]), sys.argv[2], sys.argv[3], int(sys.argv[4]), int(sys.argv[5])
EXE = Path(__file__).resolve().parent.parent / "installer/bin/ZensModpackSetup.exe"
rnd = random.Random(SEED)
def snap(g): return {p.relative_to(g).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest() for p in g.rglob("*") if p.is_file() and "zens_modpack" not in p.relative_to(g).parts[0]}
def stamp(p):
    try: return p.stat().st_mtime_ns
    except OSError: return 0
def run(g, *a, kill_in=None):
    log = W / (g.name + ".log")
    p = subprocess.Popen([str(EXE), "--silent", "--game", str(g), "--log", str(log), "--latest", URL, "--cache", CACHE, *a])
    if kill_in:
        # The clock starts when files begin to move, that is the part worth interrupting.
        end = time.time() + 40; state = g / "zens_modpack/state.json"; before = stamp(state)
        while p.poll() is None and time.time() < end and stamp(state) in (0, before): time.sleep(.002)
        time.sleep(kill_in); killed = p.poll() is None; p.kill(); p.wait(); return killed
    p.wait(); t = log.read_text("utf8")
    assert "END failed=0" in t, t[-1500:]
    return t
kills = 0
for n in range(N):
    g = W / f"kill-{SEED}-{n}-{int(time.time())}"
    for rel, text in {"PAYDAY2.exe": "x", "assets/a": "x", "WSOCK32.dll": "old blt", "IPHLPAPI.dll": "o", "dxgi.dll": "my dxvk", "ReShade.ini": "[GENERAL]\nmine=1\n", "reshade-shaders/Shaders/ReShade.fxh": "mine",
                      "reshade-shaders/Shaders/my.fx": "mine", "mods/base/mod.txt": "{}", "mods/BeardLib/x.txt": "mine", "mods/Celer/mod.txt": "mine", "mods/Own/mod.txt": '{"name":"Own"}', "mods/saves/VoidUI.txt": '{"a":1}',
                      "mods/saves/blt_data.txt": '{"profiles":[],"keybinds":[]}', "mods/saves/own.txt": "1", "assets/mod_overrides/Skin/a": "1"}.items():
        (g / rel).parent.mkdir(parents=True, exist_ok=True); (g / rel).write_text(text, "utf8")
    first = snap(g)
    keep = ["--keep-mods"] if n % 2 else []
    for _ in range(3): kills += run(g, "--reshade", *keep, kill_in=rnd.uniform(.001, 1.0))
    run(g, "--reshade", *keep)
    assert "parts are up to date" in run(g, "--reshade", "--repair"), "not complete"
    assert (g / "dxgi.dll").stat().st_size > 1e6
    kills += run(g, kill_in=rnd.uniform(.001, .3)); run(g)          # ReShade off
    now = snap(g)
    for f in ("dxgi.dll", "ReShade.ini", "reshade-shaders/Shaders/ReShade.fxh", "reshade-shaders/Shaders/my.fx"): assert now.get(f) == first[f], "ReShade off: " + f
    for _ in range(2): kills += run(g, "--uninstall", kill_in=rnd.uniform(.001, .6))
    run(g, "--uninstall")
    last = snap(g)
    assert last == first, ([k for k in first if last.get(k) != first[k]], [k for k in last if k not in first][:5])
print(f"seed {SEED}: {N} rounds, {kills} kills landed, all originals back")
