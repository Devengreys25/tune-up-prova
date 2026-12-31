#!/usr/bin/env python3
"""The zip to unpack in Jellyfin's plugins folder. Usage: package.py <publish folder> <zip>"""
import datetime, json, sys, zipfile
DLL = "Jellyfin.Plugin.TuneUp.dll"
meta = {"category": "General", "changelog": "Prova / Test", "guid": "02f49024-881b-46bc-b5ef-005969ecc7fa", "name": "Tune Up", "owner": "Devengreys25", "targetAbi": "12.0.0.0", "version": "0.1.0.0", "status": "Active", "autoUpdate": False,
        "description": "Prova cosa sa fare il computer e trova le impostazioni di riproduzione migliori. Tries what the computer can do and finds the best playback settings.",
        "overview": "Le impostazioni migliori per questo computer / The best settings for this computer",
        "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "assemblies": [DLL]}
with zipfile.ZipFile(sys.argv[2], "w", zipfile.ZIP_DEFLATED) as z:
    z.write(sys.argv[1] + "/" + DLL, "TuneUp_0.1.0.0/" + DLL)
    z.writestr("TuneUp_0.1.0.0/meta.json", json.dumps(meta, indent=2, ensure_ascii=False))
