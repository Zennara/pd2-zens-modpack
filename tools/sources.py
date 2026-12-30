"""Finds, downloads and checks the source of every mod in the pack.

Compares each download with the installed copy, file by file, and writes pack/sources.json.
Usage: sources.py [--big] [folder ...]   (--big also downloads archives over 60 MB)
"""
import hashlib
import json
import re
import subprocess
import sys
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

GAME = Path("C:/Program Files (x86)/Steam/steamapps/common/PAYDAY 2")
WORK = Path("E:/Odin/scratch/payday2/modpack")
OUT = Path(__file__).resolve().parent.parent / "pack" / "sources.json"
SEVEN = "C:/Program Files/7-Zip/7z.exe"
BIG = 60_000_000
M, O = "mods", "assets/mod_overrides"
TDLQ = "http://pd2mods.z77.fr/update/%s.zip"
NOT_MODS = {"saves", "logs", "downloads"}

# ModWorkshop mod ids. Not listed because the installed copy is repacked and has to be bundled: Rebirth SoundPack
# (49899), Xrano's Blood Decals (28726), Clear Sights (20896 mixed with 27788).
# HedyL removed the archive for FPS Gloves in TPS 2.0.7 (40378). Bundle that version with credit.
MWS = {
    M: {"AI_Teammate_Name_Tags": 60070, "Auto Fire Sound Fix": 20403, "Better Assault Indicator": 22712,
        "Better Melee Animation": 26768, "Contextual Achievements": 57336,
        "Difficulty Screen Animation": 20020, "Dynamic Weapon Animations": 45913,
        "Easy Reconnect": 58079, "Fix Blackscreen": 50665, "Fixed Crosskill sights and STRYK slide": 60069,
        "Hawks's Faithful Weapon Preview Reworked": 59654, "Infamy in Lobby": 41881,
        "Intro Cinematics": 27164, "Main Menu Music Volume": 58062, "Moving Hammer on All Pistols": 60177,
        "MultipleWeaponModRows": 39375, "PD3InteractMerged": 56153,
        "Payday2_Flamethrower_Loop_Fix": 58606, "Peer mod list highlighter": 39250, "PiP Scopes": 58907,
        "Profile Character Saver": 60125, "Rack and Reload": 58927, "RandomHeistButton": 53580,
        "Reset Inventory Profiles": 25990, "Resmod NPC Weapons": 55491, "Show Mask in Outfit Screen": 26002,
        "Show Remaining Level XP": 38457, "Show Restart Button on Briefing Screen": 53405, "Simple Backups": 59002,
        "Skip Startup Intros": 58068, "Stop the crimespree loss on crash": 19568,
        "The Fixes": 23732, "TranslucentMissionBriefingGUI": 26849,
        "AI Teammates Use Heal Animation": 51600, "AutoGibbon's Messy Package SuperBLT Half": 22209,
        "Drill Dig in": 35777, "Drop my Mag": 23156, "FexGuardFix": 29796, "First Person Armour": 34465,
        "Fix Voiceline Overlap": 38021, "Immersive Dodge Sounds": 35278,
        "Less Clones, More Face Variations - The Randomizer": 38917, "Mark Boss Enemies": 36639, "MarkCiv": 58030,
        "Preplanning Pause Info": 59848, "Scrollable menus": 18991,
        "Seamless Input Switch": 58517, "Streamlined NPC Lights": 50866,
        "WeapFactoryManager Override+Forbid Caching": 55051, "firestarter30secs v2": 50542,
        "ragdoll sounds": 41786, "stoic drop in hud fix": 40070,
        "base": 58345},
    O: {"3D weapon rails": 53714, "Ammo Pickup Outlines When Close": 60481, "Clean Sight Glass": 59795, "Consistent Equipment Textures": 57612,
        "DOOM Inspired MASK Equip": 40198, "HD Arbiter": 58678,
        "HD Contraband": 58560, "HD Six Seven": 58719, "HD Some Masks": 58726, "HD Throwables": 58722,
        "Moving Pump-Action Shotgun Bolt": 41224,
        "Old pd2_env_mid_day restoration": 56044, "Old pd2_env_night restoration": 37963,
        "PAYDAY 2 Tactical Vests - Enhanced Textures": 58063,
        "PAYDAY 2 The Payday Crew - Enhanced Textures": 57820,
        "Better Boost Icons": 24808, "Colored Weapon Mods Icons": 36755,
        "Complete FEDNET Icons": 53594, "FEDNET Icons Unofficial Update": 57062,
        "Hollywood Shootout Muzzle Flashes": 12606, "Old Sound System - Launch": 56543,
        "The Particle Massacre (no guns, blood or menu)": 37435,
        "Restoration Mod Blood Effects": 38685, "Visual Fixes & Tweaks": 37161},
}
GH = "https://github.com/"
URLS = {
    M: {**{f: TDLQ % z for f, z in {
        "Alphasort Mods": "AlphasortMods", "Anticrash": "Anticrash", "Bag Contour": "BagContour", "BuilDB": "BuilDB", "Celer": "Celer",
        "Civilian ! Marker for Drop-ins": "CivilianMarkerForDropins", "Drag and Drop Inventory": "DragDropInventory",
        "Enhanced Hitmarkers": "EnhancedHitmarkers", "Fading Contour": "FadingContour", "Flashing Swan Song": "FlashingSwanSong", "Iter": "Iter",
        "Less Inaccurate Weapon Laser": "LessInaccurateWeaponLaser", "Lobby Player Info": "LobbyPlayerInfo",
        "More Weapon Stats": "MoreWeaponStats", "No Duplicated Bullets": "NoDuplicatedBullets",
        "Pager Contour": "PagerContour", "QuickKeyboardInput": "QuickKeyboardInput", "Saw Helper": "SawHelper",
        "Search Inventory": "SearchInventory", "Simple Mod Updater": "SimpleModUpdater",
        "Yet Another Flashlight": "YetAnotherFlashlight"}.items()},
        "BeardLib": GH + "diesel-modding/PAYDAY-2-BeardLib/releases/download/5.1.3/BeardLib.zip",
        "ClientsideStealth": GH + "perry519/ClientsideStealth/releases/download/v1.0.1/ClientsideStealth.zip",
        "DeadObjectGuard": GH + "methamphetaminelab/DeadObjectGuard/archive/refs/heads/main.zip",
        "DynamicSuspicionIndicators": GH + "perry519/DynamicSuspicionIndicators/releases/download/v2.0.1/DynamicSuspicionIndicators.zip",
        "Extra Profiles and Skill Sets": GH + "ncakes/PD2-Extra-Profiles-and-Skill-Sets/releases/download/v3.0.1/Extra-Profiles-and-Skill-Sets_v3.0.1.zip",
        "Hawk": GH + "Hizuho/Hawk-Complete-Sound-Pack/releases/download/17.7/Hawk.zip",
        "OutfitStreamFix": "https://gitlab.com/payday2-mods/outfitstreamfix/-/archive/master/outfitstreamfix-master.zip",
        "Pause Menu": GH + "Jamemes/Pause-Menu/archive/refs/heads/main.zip",
        "Profile Character Saver": GH + "hypnessofficial/Character-Saving/archive/refs/heads/main.zip",
        "Radial Menu Vocalizer": GH + "Buurazu/Radial-Menu-Vocalizer/raw/main/Radial%20Menu%20Vocalizer.zip",
        "Refresh Rate Option": GH + "Jamemes/Refresh-Rate-Option/archive/refs/heads/main.zip",
        "Rich Presence Definitive": GH + "Hater-mater/PD2-RichPresenceDefinitive/releases/download/refs%2Fheads%2Fmain/pd2rpd.zip",
        "VanillaHUD Plus": "https://gitlab.com/steam-test1/alternative-updates/-/raw/main/update/vanhudplus.zip",
        "Weapon Holsters": "https://updates.hoppip.at/pd2-weapon-holsters/download",
        "Weapon Shadows": "https://updates.hoppip.at/pd2-weapon-shadows/download",
        "pd2_finished_time-main": GH + "vojin154/pd2_finished_time/archive/refs/heads/main.zip",
        "pd2-crashfixes": GH + "hcxdjkjk/pd2-crashfixes/archive/refs/heads/main.zip"},
    O: {"Hotline Miami Menu": GH + "Eightaan/mod_updates/raw/master/HotlineMiamiHud/HotlineMiamiMenu.zip",
        # Linked from the mod's ModWorkshop page (12710): "Main With Menu QF.rar".
        "Re-Texture Project": "https://drive.usercontent.google.com/download?id=161x-iRflG9vHt4d1PulVIQqIjot434fS&export=download&confirm=t"},
}


def fetch(url, timeout=60):
    # Quotes only what is not quoted yet, some ModWorkshop names hold spaces or "+".
    url = urllib.parse.quote(url, safe=":/?&=%+")
    return urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0 modpack-check"}), timeout=timeout)


def candidates(root, folder):
    if folder in URLS[root]:
        yield {"type": "url", "url": URLS[root][folder]}
    mod = MWS[root].get(folder)
    if mod:
        files = json.load(fetch(f"https://api.modworkshop.net/mods/{mod}/files"))["data"]
        files.sort(key=lambda f: f["id"], reverse=True)
        for f in files[:8]:
            yield {"type": "mws", "mod": mod, "file": f["id"], "version": f.get("version") or "",
                   "size": f.get("size") or 0, "url": f["download_url"], "changed": f["updated_at"]}


def download(src):
    key = f"mws{src['file']}" if src["type"] == "mws" else hashlib.sha1(src["url"].encode()).hexdigest()[:12]
    path = WORK / "cache" / key
    if not path.exists():
        part = path.with_suffix(".part")
        with fetch(src["url"], 120) as r, open(part, "wb") as f:
            while chunk := r.read(1 << 20):
                f.write(chunk)
        part.rename(path)
    out = WORK / "x" / key
    if not out.exists():
        r = subprocess.run([SEVEN, "x", "-y", f"-o{out}", str(path)], capture_output=True, text=True)
        if r.returncode:
            raise RuntimeError("cannot unpack: " + (r.stderr or r.stdout)[-200:])
    return path, out


def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        while chunk := f.read(1 << 20):
            h.update(chunk)
    return h.hexdigest()


def tree(base):
    return {p.relative_to(base).as_posix().lower(): p for p in base.rglob("*") if p.is_file()}


def compare(installed, out):
    """Finds the folder inside the archive that fits the installed one best."""
    have = tree(installed)
    best = None
    dirs = [out] + [d for d in out.rglob("*") if d.is_dir() and len(d.relative_to(out).parts) <= 5]
    for d in dirs:
        got = {n for n in tree(d)}
        score = len(got & have.keys()) - 0.01 * len(got - have.keys())
        if best is None or score > best[0]:
            best = (score, d)
    d = best[1]
    got = tree(d)
    return {"inside": d.relative_to(out).as_posix(),
            "changed": sorted(n for n in got.keys() & have.keys()
                              if got[n].stat().st_size != have[n].stat().st_size or sha(got[n]) != sha(have[n])),
            "missing": sorted(got.keys() - have.keys()), "extra": sorted(have.keys() - got.keys()), "same_names": len(got.keys() & have.keys())}


def check(item):
    root, folder, big = item
    res = {"dir": root, "folder": folder, "source": None, "tried": []}
    try:
        cands = list(candidates(root, folder))
    except Exception as e:
        res["error"] = str(e)[:200]
        return res
    best = None
    for src in cands:
        if src.get("size", 0) > BIG and not big:
            res["tried"].append({"skipped_big": src["size"], "file": src["file"]})
            res["big"] = True
            continue
        try:
            path, out = download(src)
            src["size"], src["sha256"] = path.stat().st_size, sha(path)
            c = compare(GAME / root / folder, out)
        except Exception as e:
            res["tried"].append({"url": src["url"], "error": str(e)[:200]})
            continue
        bad = len(c["changed"]) + len(c["missing"])
        # Count files absent from the archive too. A small add-on such as Only Jacket
        # can otherwise beat the full crew download when a few textures changed.
        score = (bad + len(c["extra"]), -c["same_names"])
        if c["same_names"] and (best is None or score < best):
            best = score
            res.update(source=src, bad=bad, diff=c)
        if score[0] == 0 and c["same_names"]:
            break
    return res


def main():
    args = sys.argv[1:]
    big = "--big" in args
    only = {a for a in args if a != "--big"}
    old = {(r["dir"], r["folder"]): r for r in json.loads(OUT.read_text("utf-8"))} if OUT.exists() else {}
    items = [(root, d.name, big) for root in (M, O) for d in sorted((GAME / root).iterdir())
             if d.is_dir() and d.name not in NOT_MODS and (not only or d.name in only)]
    with ThreadPoolExecutor(6) as pool:
        for r in pool.map(check, items):
            old[(r["dir"], r["folder"])] = r
            if r["source"]:
                d = r["diff"]
                state = "SAME" if r["bad"] == 0 else f"DIFF changed={len(d['changed'])} missing={len(d['missing'])}"
                print(f"{state:28} extra={len(d['extra'])} {r['folder']} <- {r['source']['type']} {r['source'].get('file', '')} {r['source'].get('version', '')}"
                      + ("" if r["bad"] == 0 else f"  {(d['changed'] + d['missing'])[:4]}"), flush=True)
            else:
                print(f"{'BIG' if r.get('big') else 'NONE':28} {r['folder']} {str(r.get('error') or r['tried'])[:160]}", flush=True)
    old = {k: r for k, r in old.items() if (GAME / k[0] / k[1]).is_dir()}
    OUT.write_text(json.dumps([old[k] for k in sorted(old)], indent=1, ensure_ascii=False), "utf-8")


if __name__ == "__main__":
    main()
