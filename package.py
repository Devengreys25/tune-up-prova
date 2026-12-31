#!/usr/bin/env python3
"""Makes the zip and the catalog Jellyfin installs from. A version already in the catalog is never made again:
its checksum would change. To publish a new one, change VERSION. Usage: package.py <publish folder>"""
import datetime, hashlib, json, os, sys, zipfile
DLL, REPO = "Jellyfin.Plugin.TuneUp.dll", "https://raw.githubusercontent.com/Devengreys25/tune-up-prova/main/"
VERSION = open("VERSION").read().strip()
ABOUT = {"guid": "02f49024-881b-46bc-b5ef-005969ecc7fa", "name": "Tune Up", "owner": "Devengreys25", "category": "General",
         "overview": "Le impostazioni migliori per questo computer / The best settings for this computer",
         "description": "Prova cosa sa fare il computer e trova le impostazioni di riproduzione migliori. Tries what the computer can do and finds the best playback settings."}
NEWS = open("CHANGELOG.md", encoding="utf-8").read().split("## " + VERSION + "\n")[1].split("\n## ")[0].strip()
NOW = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
catalog = json.load(open("manifest.json", encoding="utf-8")) if os.path.exists("manifest.json") else [{**ABOUT, "versions": []}]
versions = catalog[0]["versions"]
if any(v["version"] == VERSION for v in versions):
    sys.exit(print(VERSION, "is already in the catalog"))
path = f"dist/tune-up_{VERSION}.zip"
os.makedirs("dist", exist_ok=True)
with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
    z.write(sys.argv[1] + "/" + DLL, DLL)
    z.writestr("meta.json", json.dumps({**ABOUT, "changelog": NEWS, "targetAbi": "12.0.0.0", "timestamp": NOW, "version": VERSION, "status": "Active", "autoUpdate": True, "assemblies": [DLL]}, indent=2, ensure_ascii=False))
versions.insert(0, {"version": VERSION, "changelog": NEWS, "targetAbi": "12.0.0.0", "sourceUrl": REPO + path, "checksum": hashlib.md5(open(path, "rb").read()).hexdigest(), "timestamp": NOW})
json.dump(catalog, open("manifest.json", "w", encoding="utf-8"), indent=2, ensure_ascii=False)
print(path)
