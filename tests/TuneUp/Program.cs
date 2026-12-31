// Tune Up on pretend computers: what each one can do is written here, and the advice must follow from it.
//   dotnet run --project tests/TuneUp                 the pretend computers
//   dotnet run --project tests/TuneUp -- this ffmpeg  this computer, for real; prints the report
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TuneUp.Core;

var today = new Dictionary<string, string>
{
    ["HardwareAccelerationType"] = "none", ["VaapiDevice"] = "/dev/dri/renderD128", ["QsvDevice"] = "", ["HardwareDecodingCodecs"] = "h264,vc1",
    ["PreferSystemNativeHwDecoder"] = "true", ["EnableHardwareEncoding"] = "true", ["EnableDecodingColorDepth10Hevc"] = "true", ["EnableDecodingColorDepth10Vp9"] = "true",
    ["EnableIntelLowPowerH264HwEncoder"] = "false", ["EnableIntelLowPowerHevcHwEncoder"] = "false", ["EnableTonemapping"] = "false", ["EnableVppTonemapping"] = "false",
    ["AllowHevcEncoding"] = "false", ["AllowAv1Encoding"] = "false", ["EncoderPreset"] = "auto", ["EnableThrottling"] = "false", ["EnableSegmentDeletion"] = "false"
};

if (args is ["this", var ffmpeg])
{
    var folder = Directory.CreateTempSubdirectory("tuneup").FullName;
    var machine = Machine.Read();
    var last = "";
    var real = new Prober(new FfmpegRunner(ffmpeg), folder, TimeSpan.FromSeconds(6), (w, p) => { if (w != last) { Console.Error.WriteLine($"{p:P0} {last = w}"); } }, () => { });
    var (found, preset) = await real.Go(machine, CancellationToken.None);
    Directory.Delete(folder, true);
    Console.WriteLine(JsonSerializer.Serialize(Advisor.Decide(machine, found, preset, today, false, Disk.Try(Path.GetTempPath())), new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

var failures = 0;
void Expect(string what, bool ok, Report r)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what + (ok ? "" : "\n     " + string.Join("; ", r.Changes.Select(c => $"{c.Key}={c.To}({c.Reason})")) + " | " + string.Join("; ", r.Notices.Select(n => n.Kind + " " + n.Detail)) + " | best " + r.Best));
    failures += ok ? 0 : 1;
}

async Task<Report> Try(Pretend pc, Machine m, params (string, string)[] now)
{
    var settings = new Dictionary<string, string>(today);
    foreach (var (k, v) in now)
    {
        settings[k] = v;
    }

    var (ways, preset) = await new Prober(pc, "/x", TimeSpan.FromSeconds(1), (_, _) => { }, () => { }).Go(m, CancellationToken.None);
    return Advisor.Decide(m, ways, preset, settings, true);
}

static string? To(Report r, string key) => r.Changes.FirstOrDefault(c => c.Key == key)?.To;
static bool Says(Report r, string kind) => r.Notices.Any(n => n.Kind == kind);
static Machine Pc(string vendor, bool open = true, bool container = false) => new() { System = "linux", Threads = 4, Container = container, Gpus = vendor == "" ? [] : [new Gpu("/dev/dri/renderD128", vendor, open)] };

string[] modern = ["h264", "hevc", "hevc10", "mpeg2video", "vp9", "vp910", "av1"];

// A recent Intel mini PC.
var intel = new Pretend { Reads = modern, Writes = ["h264_qsv", "hevc_qsv", "h264_vaapi", "hevc_vaapi", "h264_qsv lp", "hevc_qsv lp"], Tonemaps = ["opencl", "vaapi"], Chip = 6, Cpu = 2 };
var r = await Try(intel, Pc("intel"));
Expect("recent Intel: Quick Sync, on the right device", To(r, "HardwareAccelerationType") == "qsv" && To(r, "QsvDevice") == "/dev/dri/renderD128", r);
Expect("recent Intel: the formats it reads, and VC-1 stays as it was", To(r, "HardwareDecodingCodecs") == "av1,h264,hevc,mpeg2video,vc1,vp9", r);
Expect("recent Intel: HDR colours on", To(r, "EnableTonemapping") == "true" && To(r, "EnableVppTonemapping") is null, r);
Expect("recent Intel: both ways of writing work, low power isn't touched", To(r, "EnableIntelLowPowerH264HwEncoder") is null, r);
Expect("recent Intel: writing HEVC is offered, not ticked", r.Changes.Single(c => c.Key == "AllowHevcEncoding").Optional, r);
Expect("recent Intel: no AV1 writing", To(r, "AllowAv1Encoding") is null, r);

// Already right: nothing to do.
var right = r.Changes.Where(c => !c.Optional).Select(c => (c.Key, c.To)).ToArray();
r = await Try(intel, Pc("intel"), right);
Expect("settings already right: nothing to change", r.Changes.All(c => c.Optional) && r.Notices.Count == 0, r);

// Newer chips only have low power.
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv lp", "hevc_qsv lp", "h264_vaapi lp"], Tonemaps = ["opencl"], Chip = 6, Cpu = 2 }, Pc("intel"));
Expect("Intel with low power only: turned on for both", To(r, "EnableIntelLowPowerH264HwEncoder") == "true" && To(r, "EnableIntelLowPowerHevcHwEncoder") == "true", r);

// Low power on, but the firmware isn't loaded: films don't start.
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv", "hevc_qsv"], Tonemaps = ["opencl"], Chip = 6, Cpu = 2 }, Pc("intel"), ("EnableIntelLowPowerH264HwEncoder", "true"));
Expect("low power on and not working: turned off", To(r, "EnableIntelLowPowerH264HwEncoder") == "false", r);

// An old Intel: only VAAPI, no HEVC.
r = await Try(new Pretend { Reads = ["h264", "mpeg2video"], Writes = ["h264_vaapi"], Chip = 3, Cpu = 1.2 }, Pc("intel"), ("HardwareAccelerationType", "qsv"), ("HardwareDecodingCodecs", "h264,hevc,vc1"));
Expect("old Intel set to Quick Sync: VAAPI", To(r, "HardwareAccelerationType") == "vaapi", r);
Expect("old Intel: HEVC off, it can't read it", To(r, "HardwareDecodingCodecs") == "h264,mpeg2video,vc1", r);
Expect("old Intel: writing HEVC isn't offered, 10 bit isn't judged", To(r, "AllowHevcEncoding") is null && To(r, "EnableDecodingColorDepth10Hevc") is null, r);

// Reads HEVC, not at 10 bit (6th generation).
r = await Try(new Pretend { Reads = ["h264", "hevc", "mpeg2video"], Writes = ["h264_qsv", "h264_vaapi"], Chip = 3, Cpu = 2 }, Pc("intel"));
Expect("HEVC without 10 bit: 10 bit off", To(r, "EnableDecodingColorDepth10Hevc") == "false", r);

// The drivers say yes and the picture is wrong.
r = await Try(new Pretend { Reads = modern, Writes = ["h264_vaapi"], Broken = ["hevc"], Chip = 5, Cpu = 2 }, Pc("amd"));
Expect("AMD that reads HEVC badly: HEVC stays off", To(r, "HardwareAccelerationType") == "vaapi" && To(r, "HardwareDecodingCodecs") == "av1,h264,mpeg2video,vc1,vp9", r);
r = await Try(new Pretend { Reads = modern, Writes = ["h264_vaapi"], Broken = ["write"], Chip = 5, Cpu = 2 }, Pc("amd"), ("HardwareAccelerationType", "vaapi"));
Expect("a chip that writes a wrong picture isn't used", To(r, "HardwareAccelerationType") == "none" && Says(r, "chipFails"), r);
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv", "h264_vaapi"], Tonemaps = ["opencl"], Dark = true, Chip = 5, Cpu = 2 }, Pc("intel"));
Expect("HDR that comes out black isn't turned on", To(r, "EnableTonemapping") is null, r);

// VPP only.
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv"], Tonemaps = ["vaapi"], Chip = 5, Cpu = 2 }, Pc("intel"));
Expect("no OpenCL: HDR through VPP", To(r, "EnableVppTonemapping") == "true" && To(r, "EnableTonemapping") is null, r);

// NVIDIA.
r = await Try(new Pretend { Reads = modern, Writes = ["h264_nvenc", "hevc_nvenc", "av1_nvenc"], Tonemaps = ["cuda"], Chip = 12, Cpu = 2 }, new Machine { System = "linux", Nvidia = true });
Expect("NVIDIA: NVENC, with HDR", To(r, "HardwareAccelerationType") == "nvenc" && To(r, "EnableTonemapping") == "true" && To(r, "EnableIntelLowPowerH264HwEncoder") is null, r);

// Two chips.
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv", "h264_vaapi", "h264_nvenc"], Chip = 4, Faster = "nvenc", Cpu = 2 }, Pc("intel") with { Nvidia = true });
Expect("Intel and a much faster NVIDIA: NVIDIA", r.Best == "nvenc", r);

// Not allowed to use the chip.
r = await Try(new Pretend { Cpu = 2 }, Pc("intel", open: false), ("HardwareAccelerationType", "qsv"));
Expect("no permission: says so, and changes nothing", r.Changes.Count == 0 && Says(r, "noPermission") && !Says(r, "noChip") && !Says(r, "no4k"), r);
r = await Try(new Pretend { Cpu = 2 }, Pc("", container: true));
Expect("container without the chip: says so", Says(r, "noChipContainer") && r.Changes.Count == 0, r);

// Only the processor.
r = await Try(new Pretend { Cpu = 0.6 }, Pc(""));
Expect("slow processor: a lighter preset, and the truth about 4K", To(r, "EncoderPreset") == "ultrafast" && Says(r, "tooSlow"), r);
r = await Try(new Pretend { Cpu = 5 }, Pc(""), ("EncoderPreset", "ultrafast"));
Expect("fast processor with a preset too light: back to automatic", To(r, "EncoderPreset") == "auto", r);
r = await Try(new Pretend { Cpu = 3 }, Pc(""), ("HardwareAccelerationType", "qsv"));
Expect("Quick Sync chosen and no chip at all: off", To(r, "HardwareAccelerationType") == "none", r);
r = await Try(new Pretend { Reads = modern, Writes = ["h264_vaapi"], Chip = 0.7, Cpu = 4 }, Pc("other"));
Expect("a chip slower than the film isn't used", r.Best == "none", r);

// What isn't tried isn't judged.
r = await Try(new Pretend { Cpu = 3 }, new Machine { System = "windows", Nvidia = true }, ("HardwareAccelerationType", "amf"));
Expect("Windows with AMD: nothing touched", r.Changes.Count == 0 && Says(r, "notTriedHere"), r);
r = await Try(new Pretend { Cpu = 3 }, new Machine { System = "linux" }, ("HardwareAccelerationType", "rkmpp"));
Expect("Rockchip: nothing touched", r.Changes.Count == 0 && Says(r, "notTriedHere"), r);
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv"], CannotMake = ["av1"], Chip = 5, Cpu = 2 }, Pc("intel"), ("HardwareDecodingCodecs", "av1,h264"));
Expect("a format that couldn't be tried stays on", To(r, "HardwareDecodingCodecs")!.Split(',').Contains("av1"), r);

// Several films at once.
var four = new Pretend { Reads = modern, Writes = ["h264_qsv"], Tonemaps = ["opencl"], Chip = 4.4, Cpu = 2 };
r = await Try(four, Pc("intel"));
Expect("4.4 times the speed: 4 films at once, with HDR", r.Ways.Single(w => w.Method == "qsv").Together is { } t4 && t4["1080p"] == 4 && t4["hdr"] == 4, r);
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv"], Tonemaps = ["opencl"], Chip = 6.5, Cpu = 2, AtOnce = 3 }, Pc("intel"));
Expect("fast, but the driver takes 3 films only: 3, not 6", r.Ways.Single(w => w.Method == "qsv").Together["hdr"] == 3, r);
r = await Try(new Pretend { Reads = modern, Writes = ["h264_nvenc"], Chip = 40, Cpu = 2 }, new Machine { System = "linux", Nvidia = true });
Expect("very fast: it stops trying at 8", r.Ways.Single(w => w.Method == "nvenc").Together["1080p"] == Prober.Many, r);
r = await Try(new Pretend { Cpu = 2.3 }, Pc(""));
Expect("processor: 2 Full HD films, no 4K", r.Ways[0].Together is { } tc && tc["1080p"] == 2 && !tc.ContainsKey("4k"), r);

// The i7-7700 of the first real test: everything works but one measure, and Tune Up said "processor only".
r = await Try(new Pretend { Reads = ["h264", "hevc", "hevc10", "mpeg2video", "vp8", "vp9", "vp910"], Writes = ["h264_qsv", "hevc_qsv", "h264_vaapi", "hevc_vaapi"], Tonemaps = ["opencl"], Chip = 5.4, Cpu = 4.4, NoFullHd = true }, Pc("intel"), ("HardwareAccelerationType", "qsv"));
Expect("a working chip isn't dropped for one missing measure", r.Best == "qsv" && To(r, "HardwareAccelerationType") is null, r);
Expect("... and what ffmpeg said is kept and shown", r.Ways.Single(w => w.Method == "qsv").Failed["1080p"].Contains("Cannot allocate") && Says(r, "fullHdUnsure"), r);
r = await Try(new Pretend { Reads = modern, Writes = ["h264_qsv"], Tonemaps = ["opencl"], Chip = 5.4, Cpu = 4.4, NoLoop = true }, Pc("intel"));
Expect("only the test's loop fails: measured with a long film, no alarm", r.Ways.Single(w => w.Method == "qsv").Paces["1080p"].Speed > 5 && r.Ways.Single(w => w.Method == "qsv").Together["1080p"] == 5 && !Says(r, "fullHdUnsure"), r);

// The folder of the films being converted.
Report On(Disk d) => Advisor.Decide(Pc(""), [new WayResult { Works = true }], "auto", today, true, d);
r = On(new Disk("/c", 900, 400, false, true));
Expect("plenty of room: only the pause, and as a choice", r.Changes is [{ Key: "EnableThrottling", Optional: true }] && !r.Notices.Any(n => n.Kind.StartsWith("disk")), r);
r = On(new Disk("/c", 25, 400, false, true));
Expect("little room: pause and cleaning", r.Changes.Count == 2 && r.Changes.All(c => !c.Optional), r);
r = On(new Disk("/c", 3, 12, false, true));
Expect("full and slow: says both", Says(r, "diskFull") && Says(r, "diskSlow"), r);
r = On(new Disk("/c", 200, 9000, true, true));
Expect("in memory: pause and cleaning whatever the size", To(r, "EnableSegmentDeletion") == "true" && !Says(r, "diskSlow"), r);
r = On(new Disk("/c", 200, 0, false, false));
Expect("not writable: says so and nothing else", Says(r, "diskNoWrite") && r.Changes.Count == 0, r);
var own = Disk.Try(Path.Combine(Path.GetTempPath(), "not", "there", "yet"));
Expect("a real folder is measured and left clean", own.CanWrite && own.WriteMb > 0 && own.FreeGb > 0 && Directory.GetFiles(Path.GetTempPath(), "tuneup-*.tmp").Length == 0, r);

// Why films are converted.
var log = new PlayLog([]);
var start = DateTime.UtcNow;
void Play(string id, string app, bool converting, bool? stays, int seconds, params string[] why)
{
    for (var s = 0; s <= seconds; s += 10)
    {
        log.Tell(id, app, converting, stays, why, start.AddSeconds(s));
    }
}

Play("1", "TV", true, false, 300, "SubtitleCodecNotSupported");
Play("2", "TV", true, true, 300, "AudioCodecNotSupported", "AudioChannelsNotSupported");
Play("3", "TV", false, null, 300);
Play("4", "TV", true, false, 10, "VideoCodecNotSupported");
Play("5", "Phone", true, null, 120);
var tv = log.Apps.Single(a => a.App == "TV");
Expect("a film counts once, one left at once doesn't", tv.Watched == 3 && tv.Picture == 1 && tv.Light == 1, r);
Expect("the reasons in plain groups, each once per film", tv.Why.Count == 1 && tv.Why["subtitles"] == 1 && tv.WhyLight.Count == 1 && tv.WhyLight["audio"] == 1, r);
Expect("converted without a reason: other", log.Apps.Single(a => a.App == "Phone").Why["other"] == 1, r);

Console.WriteLine(failures == 0 ? "All good." : $"{failures} failed.");
return failures;

/// <summary>A pretend computer: it looks at what ffmpeg is asked and answers as that computer would.</summary>
sealed class Pretend : IRunner
{
    public string[] Reads { get; init; } = [];
    public string[] Writes { get; init; } = [];
    public string[] Tonemaps { get; init; } = [];
    public string[] Broken { get; init; } = [];
    public string[] CannotMake { get; init; } = [];
    public bool Dark { get; init; }
    public double Chip { get; init; }
    public double Cpu { get; init; }
    public string Faster { get; init; } = "";
    public bool NoFullHd { get; init; }
    public bool NoLoop { get; init; }
    public int AtOnce { get; init; } = 99;
    private int _now;

    public Task<Run> ToTheEnd(IReadOnlyList<string> args, TimeSpan limit, CancellationToken cancel) => Task.FromResult(Answer(args));

    public async Task<Run> ForAWhile(IReadOnlyList<string> args, TimeSpan time, CancellationToken cancel)
    {
        // Films converted at once share the speed.
        Interlocked.Increment(ref _now);
        await Task.Delay(20, cancel);
        var films = Volatile.Read(ref _now);
        await Task.Delay(20, cancel);
        Interlocked.Decrement(ref _now);
        var alone = await One(args);
        return films > AtOnce ? new Run(false, "too many") : alone with { Speed = alone.Speed / films };
    }

    private Task<Run> One(IReadOnlyList<string> args)
    {
        var line = string.Join(' ', args);
        if (line.Contains("-init_hw_device"))
        {
            var same = !line.Contains("4k.mkv") && line.Contains("w=1920");
            if (same && (NoFullHd || (NoLoop && line.Contains("-stream_loop"))))
            {
                return Task.FromResult(new Run(false, "[h264_x @ 0x55] Cannot allocate memory"));
            }

            var chip = Answer(args);
            return Task.FromResult(chip with { Speed = Chip * (Faster != "" && line.Contains(Faster) ? 3 : 1), CpuLoad = 0.1 });
        }

        var speed = Cpu * (line.Contains("ultrafast") ? 1.5 : line.Contains("superfast") ? 1.2 : 1) * (line.Contains("4k.mkv") ? 0.25 : 1);
        return Task.FromResult(new Run(true, "", speed, 1));
    }

    private Run Answer(IReadOnlyList<string> args)
    {
        var line = string.Join(' ', args);
        if (line.Contains("signalstats"))
        {
            return new Run(true, Dark ? "lavfi.signalstats.YAVG=16" : "lavfi.signalstats.YAVG=110");
        }

        if (!line.Contains("-init_hw_device"))
        {
            if (line.Contains("ssim"))
            {
                return new Run(true, Broken.Contains("write") ? "All:0.31" : "All:0.97");
            }

            return new Run(!CannotMake.Any(c => line.EndsWith($"{Path.DirectorySeparatorChar}{c}.mkv")), "");
        }

        if (line.Contains("ssim"))
        {
            var film = Path.GetFileNameWithoutExtension(args[args.ToList().IndexOf("-i") + 1]);
            return new Run(Reads.Contains(film), Broken.Contains(film) ? "All:0.42" : "All:1.000000");
        }

        var encoder = args[args.ToList().IndexOf("-c:v") + 1] + (args.Contains("-low_power") ? " lp" : "");
        var tonemap = line.Contains("tonemap_opencl") ? "opencl" : line.Contains("tonemap_vaapi") ? "vaapi" : line.Contains("tonemap_cuda") ? "cuda" : null;
        var ok = Writes.Contains(encoder) && (tonemap is null || Tonemaps.Contains(tonemap));
        return new Run(ok, ok ? "" : "[h264_x @ 0x55] Error: not supported");
    }
}
