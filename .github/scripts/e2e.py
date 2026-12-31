#!/usr/bin/env python3
"""Tune Up on a real Jellyfin 12, with Jellyfin's own ffmpeg and no video chip, installed from the catalog as a user would, then with a film. Usage: e2e.py <base url>"""
import functools, http.server, json, os, subprocess, sys, tempfile, threading, time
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
expect("the folder of converted films is measured", r["Disk"]["CanWrite"] and r["Disk"]["WriteMb"] > 0 and r["Disk"]["FreeGb"] > 0, str(r["Disk"]))
expect("several films at once were tried", r["Ways"][0]["Together"].get("1080p", 0) >= 1 or r["Ways"][0]["Paces"]["1080p"]["Speed"] < 1, str(r["Ways"][0]["Together"]))

# A film, really converted, and one played as it is: the reasons are counted.
s.call("POST", "/Library/VirtualFolders?name=Films&collectionType=movies&refreshLibrary=true", {"LibraryOptions": {"PathInfos": [{"Path": "/media"}]}})
film = wait("the film", lambda: s.items("Movie"))[0]["Id"]
def play(name, method, seconds=26, starts=True):
    about = {"ItemId": film, "MediaSourceId": film, "PlaySessionId": name, "PlayMethod": method, "CanSeek": True, "PositionTicks": 0}
    s.call("POST", "/Sessions/Playing", about)
    if method == "Transcode":
        q = f"DeviceId={s.device}&MediaSourceId={film}&PlaySessionId={name}&VideoCodec=h264&AudioCodec=aac&VideoBitrate=2000000&MaxWidth=640&SegmentContainer=ts&TranscodeReasons=SubtitleCodecNotSupported&api_key={s.token}"
        s.raw("GET", f"/Videos/{film}/main.m3u8?{q}")
        code, _ = s.raw("GET", f"/Videos/{film}/hls1/main/0.ts?{q}&runtimeTicks=0&actualSegmentLengthTicks=60000000")
        expect("the film starts" if starts else "with the wrong setting the film doesn't start", (code == 200) == starts, str(code))
        if not starts:
            return s.call("POST", "/Sessions/Playing/Stopped", about)
    for i in range(0, seconds, 5):
        s.call("POST", "/Sessions/Playing/Progress", {**about, "PositionTicks": i * 10_000_000})
        time.sleep(5)
    s.call("POST", "/Sessions/Playing/Progress", {**about, "PositionTicks": seconds * 10_000_000})
    if method == "Transcode":
        expect("no check while someone watches", s.call("POST", "/TuneUp/Start").get("No") == "watching")
    s.call("POST", "/Sessions/Playing/Stopped", {**about, "PositionTicks": seconds * 10_000_000})
play("zero", "Transcode", starts=False)
s.call("POST", "/TuneUp/Apply", ["HardwareAccelerationType"])  # Tune Up's advice
play("one", "Transcode")
play("two", "DirectPlay")
plays = s.call("GET", "/TuneUp/Plays")
print(json.dumps(plays))
expect("counted: two watched, one converted for the subtitles", len(plays) == 1 and plays[0]["Watched"] == 2 and plays[0]["Picture"] == 1 and plays[0]["Why"] == {"subtitles": 1})
kept = open("e2e/config/data/tuneup/plays.json").read()
expect("nothing kept about the film, the person or the device", not any(x in kept for x in ("Prova", film, "reef-e2e", '"ci"', s.user)), kept)
s.call("POST", "/TuneUp/Forget")
expect("starts again from nothing", s.call("GET", "/TuneUp/Plays") == [] and not os.path.exists("e2e/config/data/tuneup/plays.json"))
Server.finish()
