"""Compares an installed test copy with the real game folder, file by file. Usage: compare.py <copy> [no-hd]"""
import json, sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from build import CONF, GAME, MO, sha_file, tree, wanted_files
copy = Path("\\\\?\\" + str(Path(sys.argv[1]).resolve()))
real = Path("\\\\?\\" + str(GAME.resolve()))
bad = n = 0
def h(p): return sha_file(p)
for root in ("mods", MO):
    names = {p.name for p in (real / root).iterdir() if p.is_dir()} - set(CONF["not_in_pack"]) - {"saves", "logs", "downloads"}
    if "no-hd" in sys.argv: names -= set(CONF["hd"])
    got = {p.name for p in (copy / root).iterdir() if p.is_dir()} - {"saves", "logs", "downloads", "Zen's Modpack"}
    if names != got: print("folders differ", names ^ got); bad += 1
    for name in sorted(names & got):
        a, b = wanted_files(real / root / name, name), wanted_files(copy / root / name, name)
        la, lb = {k.lower(): v for k, v in a.items()}, {k.lower(): v for k, v in b.items()}
        both = sorted(la.keys() & lb.keys())
        with ThreadPoolExecutor(8) as pool:
            diff = [k for k, x, y in zip(both, pool.map(h, [la[k] for k in both]), pool.map(h, [lb[k] for k in both])) if x != y]
        n += len(both)
        odd = sorted(la.keys() ^ lb.keys())
        if diff or odd: print(name, "different:", diff[:3], len(diff), "only one side:", odd[:4], len(odd)); bad += 1
for f in ("WSOCK32.dll", "dxgi.dll"):
    if (copy / f).exists(): print(f, "same" if h(copy / f) == h(real / f) else "DIFFERENT")
print(n, "files compared,", bad, "folders with differences")
