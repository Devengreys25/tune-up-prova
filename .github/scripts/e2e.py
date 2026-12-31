#!/usr/bin/env python3
"""Tune Up on a real Jellyfin 12, with Jellyfin's own ffmpeg and no video chip, installed from the catalog as a user would. Usage: e2e.py <base url>"""
import functools, http.server, json, os, subprocess, sys, tempfile, threading
from reef_test import Server

s = Server(sys.argv[1])
expect, wait = Server.expect, Server.wait
s.first_run()

# The catalog in this folder, served from here instead of GitHub.
HERE = "http://host.docker.internal:2600/"
served = tempfile.mkdtemp()
text = open("manifest.json", encoding="utf-8").read()
version = json.loads(text)[0]["versions"][0]
name = os.path.basename(version["sourceUrl"])
open(served + "/manifest.json", "w").write(text.replace(version["sourceUrl"], HERE + name))
open(served + "/" + name, "wb").write(open("dist/" + name, "rb").read())
threading.Thread(target=http.server.ThreadingHTTPServer(("0.0.0.0", 2600), functools.partial(http.server.SimpleHTTPRequestHandler, directory=served)).serve_forever, daemon=True).start()
s.call("POST", "/Repositories", [{"Name": "Tune Up", "Url": HERE + "manifest.json", "Enabled": True}])
expect("listed in the catalog", any(p["name"] == "Tune Up" for p in s.call("GET", "/Packages")))
s.call("POST", "/Packages/Installed/Tune%20Up?version=" + version["version"])
wait("the download", lambda: any(p["Name"] == "Tune Up" for p in s.plugins()))
subprocess.run(["docker", "restart", "jellyfin"], check=True)
wait("Jellyfin again", lambda: any(p["Name"] == "Tune Up" and p["Status"] == "Active" for p in s.plugins()))
mine = [p for p in s.plugins() if p["Name"] == "Tune Up"]
expect("loaded", bool(mine) and mine[0]["Status"] == "Active", str(mine))
expect("closed to who isn't signed in", Server(sys.argv[1], "nobody").raw("GET", "/TuneUp/Status")[0] == 401)
code, page = s.raw("GET", "/web/ConfigurationPage?name=TuneUp")
expect("its page opens", code == 200 and b"TuneUpPage" in page, str(code))

encoding = lambda: s.call("GET", "/System/Configuration/encoding")
before = encoding()
before["HardwareAccelerationType"] = "qsv"  # a choice that can't work here
s.call("POST", "/System/Configuration/encoding", before)
before = encoding()
expect("starts", s.call("POST", "/TuneUp/Start").get("No") is None)
expect("one at a time", s.call("POST", "/TuneUp/Start").get("No") == "running")
state = wait("the check", lambda: (lambda x: x if not x["Running"] else None)(s.call("GET", "/TuneUp/Status")), 600)
r = state["Report"]
print(json.dumps(r, indent=1))
expect("finished", state["Ended"] == "done")
expect("nothing changed by itself", encoding() == before)
expect("measured the processor", r["Ways"][0]["Paces"].get("1080p", {}).get("Speed", 0) > 0)
expect("Jellyfin's own ffmpeg is recognised, HDR colours measured", not any(n["Kind"] == "otherFfmpeg" for n in r["Notices"]) and "hdr-cpu" in r["Ways"][0]["Paces"])
expect("advises to turn the missing chip off", any(c["Key"] == "HardwareAccelerationType" and c["To"] == "none" for c in r["Changes"]))
s.call("POST", "/TuneUp/Apply", ["HardwareAccelerationType"])
after = encoding()
expect("changed that setting and no other", after == {**before, "HardwareAccelerationType": "none"}, str({k: v for k, v in after.items() if before[k] != v}))
s.call("POST", "/TuneUp/Undo")
expect("put back exactly as it was", encoding() == before)
Server.finish()
