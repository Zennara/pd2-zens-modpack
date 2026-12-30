# Zen's Modpack

Installer and updater for a PAYDAY 2 modpack (64-bit version of the game).

## Install

1. Download `ZensModpackSetup.exe` from the newest release and open it.
2. Windows may warn about an unknown publisher: click More info, then Run anyway.
3. Click Install, then start PAYDAY 2 from Steam like always.

Your own mods go to a backup folder inside the game folder. Uninstall puts them and your settings back.
When a new version is out, the main menu shows "Modpack update available".

Each mod is downloaded from its author's own link. The release only holds what has no working direct
link, and copies of small mods whose link always gives the newest version instead of the one in the pack.

The pack includes [Heister - FPS Gloves in TPS 2.0.7](https://modworkshop.net/mod/40378) by HedyL
with the author's permission to redistribute it for free with credit.

## How it works

- `tools/sources.py` finds the download of every installed mod and compares it with the installed copy.
- `pack/pack.json` says what is in the pack: optional parts, bundled mods, settings files.
- `tools/build.py` writes `dist/v<VERSION>/`: the manifest (link, hash and local edits per mod, the hash of
  every file, settings), the bundled zips, `latest.json` and the installer.
- `installer/` is the setup program. It only accepts files whose hash matches. State and backups are in
  `<game>/zens_modpack/`.
- `mod/` shows the update notice and turns off the separate update checks of the mods in the pack.
- An update changes a setting only when the pack changed it and the player did not.

## Making a release

1. `python -X utf8 tools/sources.py --big`, and look at every line that is not SAME.
2. Set `VERSION` and `pack/notes.txt`.
3. `dotnet build installer -c Release -p:Version=<version>` (needs 7-Zip installed).
4. `python -X utf8 tools/build.py`
5. Upload the files of `dist/v<version>/` to a release with the tag `v<version>`, then commit its
   `latest.json` to the root of `main`. Friends get the notice from that file.

## Tests

- `tools/compare.py <copy>` compares an installed copy with the real game folder.
- `tools/killtest.py` kills the installer at random moments and checks that nothing of the player is lost.
- `ZensModpackSetup.exe --silent --game <dir> --latest <url> --log <file> [--no-hd] [--reshade] [--keep-mods] [--repair | --reset | --uninstall]`
