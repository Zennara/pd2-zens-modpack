"""Builds a pack release into dist/<version>/: manifest.json, latest.json, bundled zips and the setup exe.

Usage: build.py [--base URL]   (base is where release files are served from, for local tests)
Run sources.py first. The game folder is the source of truth: every file a friend ends up with is
checked against the hash of the file installed here.
"""
import difflib
import gzip
import hashlib
import io
import json
import re
import shutil
import sys
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.parse import quote

ROOT = Path(__file__).resolve().parent.parent
GAME = Path("C:/Program Files (x86)/Steam/steamapps/common/PAYDAY 2")
WORK = Path("E:/Odin/scratch/payday2/modpack")
CONF = json.loads((ROOT / "pack" / "pack.json").read_text("utf-8"))
VERSION = (ROOT / "VERSION").read_text().strip()
MO = "assets/mod_overrides"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def sha_file(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        while chunk := f.read(1 << 20):
            h.update(chunk)
    return h.hexdigest()


def tree(base):
    return {p.relative_to(base).as_posix(): p for p in base.rglob("*") if p.is_file()}


def text(b):
    return b.decode("latin-1")


def line_edits(old, new):
    """Edits as [first line, lines removed, [new lines]], from the last one to the first."""
    a, b = text(old).split("\n"), text(new).split("\n")
    ops = difflib.SequenceMatcher(None, a, b, autojunk=False).get_opcodes()
    return [[i1, i2 - i1, b[j1:j2]] for tag, i1, i2, j1, j2 in reversed(ops) if tag != "equal"]


def apply_edits(old, edits):
    a = text(old).split("\n")
    for start, count, lines in edits:
        a[start:start + count] = lines
    return "\n".join(a).encode("latin-1")


def bundle(name, files, out):
    """Zips files with fixed dates, so the same content always gives the same hash."""
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for rel in sorted(files):
            info = zipfile.ZipInfo(rel, (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, files[rel].read_bytes())
    data = buf.getvalue()
    return asset(name, data, out)


def asset_name(name):
    # GitHub renames files with other characters or several dots in a row, which would break their links.
    return re.sub(r"\.{2,}", ".", re.sub(r"[^A-Za-z0-9_.-]", ".", name)).strip(".")


def asset(name, data, out):
    """A file uploaded with an earlier release is linked there instead of being uploaded again."""
    h = sha(data)
    done = ASSETS.get(h)
    if not done:
        done = ASSETS[h] = f"v{VERSION}/{asset_name(name)}"
    if done.startswith(f"v{VERSION}/"):
        (out / done.split("/")[1]).write_bytes(data)
    return {"asset": done, "sha256": h, "size": len(data)}


def wanted_files(folder_path, name):
    skip = CONF["runtime_files"].get(name, [])
    return {r: p for r, p in tree(folder_path).items()
            if not any(r == s or r.startswith(s.rstrip("/") + "/") for s in skip)}


def file_list(files):
    return [[r, files[r].stat().st_size, sha_file(files[r])] for r in sorted(files, key=str.lower)]


def from_archive(item, row, have):
    """Works out what has to change between the author's archive and the installed copy."""
    src = row["source"]
    key = f"mws{src['file']}" if src["type"] == "mws" else hashlib.sha1(src["url"].encode()).hexdigest()[:12]
    base = WORK / "x" / key / row["diff"]["inside"]
    got = tree(base)
    low_have = {r.lower(): r for r in have}
    ops, gone, names = [], {}, {}
    for r, p in got.items():
        if r.lower() in low_have:
            names[r.lower()] = r
        else:
            gone[sha_file(p)] = r
    for low, r in low_have.items():
        if low in names:
            a, b = got[names[low]], have[r]
            if a.stat().st_size == b.stat().st_size and sha_file(a) == sha_file(b):
                continue
            same = next((g for g, q in got.items() if q.stat().st_size == b.stat().st_size and sha_file(q) == sha_file(b)), None)
            if same:
                # One of the options the author ships in another folder of the same archive.
                ops.insert(0, {"op": "copy", "from": same, "to": r})
                continue
            ops.append({"op": "edit", "path": r, "lines": line_edits(a.read_bytes(), b.read_bytes())})
            assert apply_edits(a.read_bytes(), ops[-1]["lines"]) == b.read_bytes(), r
        else:
            moved = gone.pop(sha_file(have[r]), None)
            if moved:
                ops.append({"op": "move", "from": moved, "to": r})
            else:
                ops.append({"op": "edit", "path": r, "lines": line_edits(b"", have[r].read_bytes())})
    ops += [{"op": "del", "path": r} for r in sorted(gone.values())]
    added = sum(len(l) for o in ops if o["op"] == "edit" for _, _, ls in o["lines"] for l in ls)
    assert added < 200_000, f"{item['folder']}: {added} characters of edits, is the source right?"
    item.update(inside="" if row["diff"]["inside"] == "." else row["diff"]["inside"], ops=ops)
    item["src"] = [{"url": quote(src["url"], safe=":/?&=%+"), "sha256": src["sha256"], "size": src["size"]}]
    return WORK / "cache" / key


def make_item(row, out):
    root, name = row["dir"], row["folder"]
    item = {"dir": root, "folder": name, "group": "hd" if name in CONF["hd"] else "core"}
    path = GAME / root / name
    newer = name in CONF["take_newest"]
    if newer:
        # A partial download can be the only candidate if the full archive was skipped.
        # Never silently drop installed assets when using the author's newer files.
        missing = [p for p in row["diff"]["extra"] if Path(p).name.lower() != "desktop.ini"]
        if missing:
            raise ValueError(f"{name}: incomplete archive, missing {missing[:3]}. Check sources.py --big.")
        src = row["source"]
        key = f"mws{src['file']}" if src["type"] == "mws" else hashlib.sha1(src["url"].encode()).hexdigest()[:12]
        path = WORK / "x" / key / row["diff"]["inside"]
    have = wanted_files(path, name)
    if row["source"]:
        cache = from_archive(item, row, have)
        if row["source"]["type"] == "url" and name not in CONF["never_bundle"]:
            # These links always serve the newest version, so an exact copy is the second choice.
            item["src"].append(asset(f"copy-{name}.zip", cache.read_bytes(), out))
    else:
        assert name not in CONF["never_bundle"], name
        item.update(inside="", ops=[], src=[bundle(f"{name}.zip", have, out)])
    item["files"] = file_list(have)
    return item


def loose_items(out):
    """Files that go next to the game's exe instead of into a mod folder."""
    for c in CONF["loose"]:
        src = {k: c[k] for k in ("url", "sha256", "size") if k in c}
        if "bundle" in c:
            src = bundle(c["folder"] + ".zip", {r: GAME / r for d in c["bundle"] for r in
                         ([d] if (GAME / d).is_file() else [f"{d}/{x}" for x in tree(GAME / d)])}, out)
            files = [r for d in c["bundle"] for r in ([d] if (GAME / d).is_file() else [f"{d}/{x}" for x in tree(GAME / d)])]
            ops = []
        else:
            files = list(c["files"].values())
            ops = [{"op": "move", "from": a, "to": b} for a, b in c["files"].items() if a != b]
        yield {"dir": "", "folder": "", "name": c["folder"], "group": c["group"], "inside": "", "only": True, "ops": ops, "src": [src],
               "files": file_list({f: GAME / f for f in files})}


def settings():
    res = []
    for path, kind in CONF["settings"].items():
        data = (GAME / path).read_bytes().decode("utf-8")
        if kind == "blt":
            d = json.loads(data)
            ours = set(CONF["not_in_pack"])
            active = d["profiles"][d["profile_index"] - 1]["name"]
            d["profiles"] = [p for p in d["profiles"] if p["name"] not in CONF["skip_profiles"]]
            d["profile_index"] = [p["name"] for p in d["profiles"]].index(active) + 1
            for p in d["profiles"]:
                p["mods"] = {k: {"enabled": v["enabled"], "safe": True} for k, v in p["mods"].items()
                             if k not in ours and (GAME / "mods" / k).is_dir()}
            data = json.dumps({"profiles": d["profiles"], "profile_index": d["profile_index"],
                               "keybinds": [k for k in d["keybinds"] if k.get("pc")]}, ensure_ascii=False)
        elif kind == "ini":
            data = "\r\n".join(l for l in data.splitlines() if not l.startswith("IntermediateCachePath=")) + "\r\n"
        # Things a mod remembers from my last session, which are no settings to share.
        fixed = CONF["settings_fixed"].get(path)
        if fixed:
            d = json.loads(data)
            for where, value in fixed.items():
                *parents, last = where.split("/")
                node = d
                for part in parents:
                    node = node[part]
                node[last] = value
            data = json.dumps(d, ensure_ascii=False)
        for bad in ("76561", "Keagan", "\\Users\\"):
            assert bad not in data, f"{path} holds personal data: {bad}"
        res.append({"path": path, "kind": kind, "group": "reshade" if path.startswith("ReShade") else "core", "data": data})
    return res


def main():
    global ASSETS
    args = sys.argv[1:]
    base = args[args.index("--base") + 1] if "--base" in args else CONF["base"]
    out = ROOT / "dist" / f"v{VERSION}"
    if out.exists():
        shutil.rmtree(out)
    out.mkdir(parents=True)
    index = ROOT / "pack" / "assets.json"
    ASSETS = json.loads(index.read_text()) if index.exists() else {}
    ASSETS = {h: a for h, a in ASSETS.items() if not a.startswith(f"v{VERSION}/")}
    rows = [r for r in json.loads((ROOT / "pack" / "sources.json").read_text("utf-8")) if r["folder"] not in CONF["not_in_pack"]]
    here = {(d, p.name) for d in ("mods", MO) for p in (GAME / d).iterdir() if p.is_dir()} - {("mods", s) for s in ("saves", "logs", "downloads")}
    listed = {(r["dir"], r["folder"]) for r in rows}
    want = {k for k in here if k[1] not in CONF["not_in_pack"]}
    assert listed == want, f"run sources.py: not listed {want - listed}, gone {listed - want}"
    unsourced = {r["folder"] for r in rows if not r["source"]}
    assert unsourced == set(CONF["bundled"]), f"bundled list is off: {unsourced ^ set(CONF['bundled'])}"
    with ThreadPoolExecutor(6) as pool:
        items = list(pool.map(lambda r: make_item(r, out), rows))
    own = tree(ROOT / "mod" / "Zen's Modpack")
    # Lua fixes that live in Zen's Mod Updater, which is not in the pack.
    own |= {f: GAME / "mods" / "Zen's Mod Updater" / f for f in CONF["from_updater"]}
    items.append({"dir": "mods", "folder": "Zen's Modpack", "group": "core", "inside": "", "ops": [],
                  "src": [bundle("Zen's Modpack.zip", own, out)], "files": file_list(own)})
    items += list(loose_items(out))
    for i in items:
        i["id"] = sha(json.dumps([i["dir"], i["folder"], i["files"]], sort_keys=True).encode())[:16]
    names = set()
    for r in rows:
        txt = GAME / r["dir"] / r["folder"] / "mod.txt"
        found = re.search(r'"name"\s*:\s*"([^"]+)"', txt.read_text("utf-8", "replace")) if txt.exists() else None
        names |= {found.group(1)} if found else set()
    manifest = {"format": 1, "names": sorted(names), "version": VERSION, "game_build": CONF["game_build"], "conflicts": CONF["conflicts"],
                "items": items, "settings": settings()}
    raw = json.dumps(manifest, ensure_ascii=False, separators=(",", ":")).encode()
    packed = gzip.compress(raw, 9, mtime=0)
    (out / "manifest.json.gz").write_bytes(packed)
    exe = ROOT / "installer" / "bin" / "ZensModpackSetup.exe"
    latest = {"version": VERSION, "base": base, "notes": (ROOT / "pack" / "notes.txt").read_text("utf-8").strip(),
              "manifest": {"asset": f"v{VERSION}/manifest.json.gz", "sha256": sha(packed), "size": len(packed)}}
    if exe.exists():
        shutil.copy2(exe, out / exe.name)
        latest["installer"] = {"version": VERSION, "asset": f"v{VERSION}/{exe.name}", "sha256": sha_file(exe), "size": exe.stat().st_size}
    (out / "latest.json").write_text(json.dumps(latest, indent=1, ensure_ascii=False), "utf-8")
    index.write_text(json.dumps(ASSETS, indent=1))
    g = lambda n: sum(i["src"][0]["size"] for i in items if i["group"] == n) / 1e6
    print(f"{len(items)} items, {sum(len(i['files']) for i in items)} files, manifest {len(raw) / 1e6:.1f} MB ({len(packed) / 1e6:.2f} packed)")
    print("downloads MB:", {n: round(g(n)) for n in ("core", "hd", "reshade")})
    print("release files:", len(list(out.iterdir())), f"{sum(f.stat().st_size for f in out.iterdir()) / 1e6:.0f} MB")
    print("edited mods:", [(i["folder"], len(i["ops"])) for i in items if i["ops"]])


if __name__ == "__main__":
    main()
