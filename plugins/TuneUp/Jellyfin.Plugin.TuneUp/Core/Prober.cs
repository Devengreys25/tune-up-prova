using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>
/// Tries every way this computer has of converting video. The films are made here, on the spot: nobody's library is read.
/// A format counts only if the picture that comes out is the one that went in.
/// </summary>
public sealed partial class Prober
{
    /// <summary>More films than this at once aren't tried: a home doesn't watch more.</summary>
    public const int Many = 8;

    private static readonly TimeSpan Short = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Making = TimeSpan.FromMinutes(4);

    // Small films, one per format. VC-1 is missing: ffmpeg can't write it, so it can't be tried.
    private static readonly (string Name, string[] Encoder)[] Small =
    [
        ("h264", ["-pix_fmt", "yuv420p", "-c:v", "libx264", "-preset", "veryfast"]),
        ("hevc", ["-pix_fmt", "yuv420p", "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "log-level=error"]),
        ("hevc10", ["-pix_fmt", "yuv420p10le", "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "log-level=error"]),
        ("mpeg2video", ["-pix_fmt", "yuv420p", "-c:v", "mpeg2video", "-b:v", "8M"]),
        ("vp8", ["-pix_fmt", "yuv420p", "-c:v", "libvpx", "-b:v", "4M", "-deadline", "realtime", "-cpu-used", "8"]),
        ("vp9", ["-pix_fmt", "yuv420p", "-c:v", "libvpx-vp9", "-b:v", "4M", "-deadline", "realtime", "-cpu-used", "8"]),
        ("vp910", ["-pix_fmt", "yuv420p10le", "-profile:v", "2", "-c:v", "libvpx-vp9", "-b:v", "4M", "-deadline", "realtime", "-cpu-used", "8"]),
        ("av1", ["-pix_fmt", "yuv420p", "-c:v", "libsvtav1", "-preset", "12"])
    ];

    private readonly IRunner _run;
    private readonly string _folder;
    private readonly TimeSpan _pace;
    private readonly Action<string, double> _progress;
    private readonly Action _mayGoOn;
    private int _steps;
    private int _step;

    /// <summary>Initializes a new instance of the <see cref="Prober"/> class.</summary>
    /// <param name="run">Runs ffmpeg.</param>
    /// <param name="folder">An empty folder for the test films.</param>
    /// <param name="pace">How long each speed is measured for.</param>
    /// <param name="progress">Told what is being tried and how far it is, 0 to 1.</param>
    /// <param name="mayGoOn">Asked before every test: it throws when the check must stop.</param>
    public Prober(IRunner run, string folder, TimeSpan pace, Action<string, double> progress, Action mayGoOn)
    {
        _run = run;
        _folder = folder;
        _pace = pace;
        _progress = progress;
        _mayGoOn = mayGoOn;
    }

    /// <summary>Tries everything.</summary>
    /// <param name="machine">The computer.</param>
    /// <param name="cancel">Cancellation.</param>
    /// <returns>The results, the processor first, and the preset it holds.</returns>
    public async Task<(List<WayResult> Ways, string Preset)> Go(Machine machine, CancellationToken cancel)
    {
        var ways = Way.For(machine);
        _steps = Small.Length + 2 + 4 + 5 + (ways.Count * (Small.Length + 10));
        var ready = new List<string>();
        foreach (var (name, encoder) in Small)
        {
            Step("making");
            var made = await _run.ToTheEnd(["-f", "lavfi", "-i", "testsrc2=s=1280x720:r=24:d=1", .. encoder, "-y", Film(name)], Short, cancel).ConfigureAwait(false);
            if (made.Ok)
            {
                ready.Add(name);
            }
        }

        // Grain makes them as heavy to read as a real film.
        Step("making");
        await _run.ToTheEnd(["-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=24:d=4,noise=alls=12:allf=t", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-b:v", "10M", "-y", Film("1080p")], Making, cancel).ConfigureAwait(false);
        Step("making");
        await _run.ToTheEnd(["-f", "lavfi", "-i", "testsrc2=s=3840x2160:r=24:d=2,noise=alls=12:allf=t", "-pix_fmt", "yuv420p10le", "-c:v", "libx265", "-preset", "ultrafast", "-b:v", "40M",
            "-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc",
            "-x265-params", "log-level=error:hdr10=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,50):max-cll=1000,400",
            "-y", Film("4k")], Making, cancel).ConfigureAwait(false);

        var (cpu, preset) = await Processor(cancel).ConfigureAwait(false);
        var all = new List<WayResult> { cpu };
        foreach (var way in ways)
        {
            all.Add(await Chip(way, ready, cancel).ConfigureAwait(false));
        }

        await Together(ways, Advisor.Best(all), preset, cancel).ConfigureAwait(false);
        return (all, preset);
    }

    // One film at a time says little about four: the memory, the decoder or the driver may give up before the speed does.
    private async Task Together(IReadOnlyList<Way> ways, WayResult best, string preset, CancellationToken cancel)
    {
        var way = ways.FirstOrDefault(w => w.Method == best.Method && w.Node == best.Node);
        var tonemap = best.Paces.Where(p => p.Key.StartsWith("hdr-", StringComparison.Ordinal) && p.Value.Speed >= 1).Select(p => p.Key[4..]).FirstOrDefault();
        var encoder = way is null ? ["-c:v", "libx264", "-preset", preset == "auto" ? "veryfast" : preset, "-crf", "23"] : Encoder(way, "h264", !best.Writes.Contains("h264"));
        foreach (var what in new[] { "1080p", way is not null && tonemap is not null ? "hdr" : "4k" })
        {
            var alone = best.Paces.GetValueOrDefault(what == "hdr" ? "hdr-" + tonemap : what)?.Speed ?? 0;
            if (alone < 1)
            {
                continue;
            }

            // Where playing it over and over is what fails, the long film takes its place.
            string[] input = way is not null && what == "1080p" && best.Failed.ContainsKey("loop") ? [.. way.Open, .. way.Decode, "-i", Film("long")] : way is null ? ["-stream_loop", "-1", "-i", Film(what)] : [.. way.Open, .. way.Decode, "-stream_loop", "-1", "-i", Film(what == "hdr" ? "4k" : what)];
            var filter = way is null ? "scale=1920:1080,format=yuv420p" : way.Shrink(what == "hdr" ? tonemap! : "none");
            async Task<bool> Hold(int films)
            {
                Step("together");
                var runs = await Task.WhenAll(Enumerable.Range(0, films).Select(_ => Pace(input, [], filter, encoder, cancel, true))).ConfigureAwait(false);
                return runs.All(r => r.Ok && r.Speed >= 1);
            }

            // From the guess, up while it holds or down until it does.
            var n = Math.Clamp((int)alone, 1, Many);
            var held = n == 1 ? 1 : 0;
            if (n == 1 || await Hold(n).ConfigureAwait(false))
            {
                held = n;
                while (held < Many && await Hold(held + 1).ConfigureAwait(false))
                {
                    held++;
                }
            }
            else
            {
                while (--n > 1 && !await Hold(n).ConfigureAwait(false))
                {
                }

                held = Math.Max(1, n);
            }

            best.Together[what] = held;
        }
    }

    private async Task<(WayResult Result, string Preset)> Processor(CancellationToken cancel)
    {
        var result = new WayResult { Works = true, Writes = { "h264" } };
        var preset = "ultrafast";

        // "auto" is veryfast in Jellyfin. A quicker one is worse to look at: only if this processor can't keep up.
        foreach (var p in new[] { "veryfast", "superfast", "ultrafast" })
        {
            Step("cpu");
            var run = await Pace(["-i", Film("1080p")], [], "scale=1920:1080,format=yuv420p", ["-c:v", "libx264", "-preset", p, "-crf", "23"], cancel).ConfigureAwait(false);
            if (run.Ok)
            {
                result.Paces["1080p"] = new Pace(run.Speed, run.CpuLoad);
            }

            preset = p;
            if (run.Speed >= Advisor.Comfortable)
            {
                break;
            }
        }

        Step("cpu");
        var big = await Pace(["-i", Film("4k")], [], "scale=1920:1080,format=yuv420p", ["-c:v", "libx264", "-preset", preset, "-crf", "23"], cancel).ConfigureAwait(false);
        if (big.Ok)
        {
            result.Paces["4k"] = new Pace(big.Speed, big.CpuLoad);
        }

        // Jellyfin's own filter for the colours: other builds of ffmpeg don't have it.
        var hdr = await Pace(["-i", Film("4k")], [], "scale=1920:1080,tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p", ["-c:v", "libx264", "-preset", preset, "-crf", "23"], cancel).ConfigureAwait(false);
        if (hdr.Ok)
        {
            result.Paces["hdr-cpu"] = new Pace(hdr.Speed, hdr.CpuLoad);
        }

        return (result, preset == "veryfast" ? "auto" : preset);
    }

    private async Task<WayResult> Chip(Way way, List<string> ready, CancellationToken cancel)
    {
        var result = new WayResult { Method = way.Method, Node = way.Node, Vendor = way.Vendor };
        var start = _step;
        string log = string.Empty;
        foreach (var codec in new[] { "h264", "hevc", "av1" })
        {
            Step(way.Method);
            var (good, said) = await WritesWell(way, codec, false, cancel).ConfigureAwait(false);
            if (good)
            {
                result.Writes.Add(codec);
            }
            else if (codec == "h264")
            {
                log = said;
            }

            if (way.Vendor == "intel" && codec != "av1" && (await WritesWell(way, codec, true, cancel).ConfigureAwait(false)).Good)
            {
                result.Writes.Add(codec + "lp");
            }
        }

        result.Works = result.Writes.Contains("h264") || result.Writes.Contains("h264lp");
        if (!result.Works)
        {
            result.Why = LastWords(log);
            _step = start + Small.Length + 10;
            return result;
        }

        foreach (var name in ready)
        {
            Step(way.Method);
            result.Tried.Add(name);
            if (await ReadsWell(way, name, cancel).ConfigureAwait(false))
            {
                result.Reads.Add(name);
            }
        }

        var encoder = Encoder(way, "h264", !result.Writes.Contains("h264"));
        if (result.Reads.Contains("h264"))
        {
            Step(way.Method);
            if (!await Measure(result, "1080p", way, "1080p", way.Shrink(), encoder, cancel).ConfigureAwait(false))
            {
                await FullHdAnotherWay(result, way, encoder, cancel).ConfigureAwait(false);
            }
        }

        if (result.Reads.Contains("hevc10"))
        {
            Step(way.Method);
            await Measure(result, "4k", way, "4k", way.Shrink(), encoder, cancel).ConfigureAwait(false);
            foreach (var how in way.Method == "nvenc" ? new[] { "cuda" } : way.Vendor == "intel" ? new[] { "opencl", "vpp" } : new[] { "opencl" })
            {
                Step(way.Method);
                if (await ColoursWell(way, how, encoder, cancel).ConfigureAwait(false))
                {
                    await Measure(result, "hdr-" + how, way, "4k", way.Shrink(how), encoder, cancel).ConfigureAwait(false);
                }
            }
        }

        _step = start + Small.Length + 10;
        return result;
    }

    // The film made by the chip, read back by the processor, must look like the original.
    private async Task<(bool Good, string Log)> WritesWell(Way way, string codec, bool lowPower, CancellationToken cancel)
    {
        var made = Film("out");
        var run = await _run.ToTheEnd([.. way.Open, "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=24:d=1", "-vf", way.Upload, .. Encoder(way, codec, lowPower), "-y", made], Short, cancel).ConfigureAwait(false);
        if (!run.Ok)
        {
            return (false, run.Log);
        }

        var same = await _run.ToTheEnd(["-i", made, "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=24:d=1", "-filter_complex", "[0:v]format=yuv420p,setpts=N/24/TB[a];[1:v]format=yuv420p,setpts=N/24/TB[b];[a][b]ssim", "-f", "null", "-"], Short, cancel).ConfigureAwait(false);
        return (same.Ok && Likeness(same.Log) >= 0.9, same.Log);
    }

    // Read by the chip and by the processor: the two pictures must be the same.
    private async Task<bool> ReadsWell(Way way, string name, CancellationToken cancel)
    {
        var ten = name.EndsWith("10", StringComparison.Ordinal);
        var (raw, plain) = ten ? ("p010le", "yuv420p10le") : ("nv12", "yuv420p");
        var run = await _run.ToTheEnd([.. way.Open, .. way.Decode, "-i", Film(name), "-i", Film(name), "-filter_complex",
            $"[0:v]hwdownload,format={raw},format={plain}[a];[1:v]format={plain}[b];[a][b]ssim", "-f", "null", "-"], Short, cancel).ConfigureAwait(false);
        return run.Ok && Likeness(run.Log) >= 0.98;
    }

    // A driver can say yes and give back a black or white film.
    private async Task<bool> ColoursWell(Way way, string how, string[] encoder, CancellationToken cancel)
    {
        var made = Film("out");
        var run = await _run.ToTheEnd([.. way.Open, .. way.Decode, "-i", Film("4k"), "-vf", way.Shrink(how), "-frames:v", "12", .. encoder, "-y", made], Short, cancel).ConfigureAwait(false);
        if (!run.Ok)
        {
            return false;
        }

        var look = await _run.ToTheEnd(["-i", made, "-vf", "signalstats,metadata=print:key=lavfi.signalstats.YAVG", "-f", "null", "-"], Short, cancel).ConfigureAwait(false);
        var light = Light().Matches(look.Log).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        return look.Ok && light.Count > 0 && light.Average() is > 30 and < 220;
    }

    // The Full HD measure didn't work. Is it the test, which plays a short film over and over, or the chip with a film that keeps its size?
    private async Task FullHdAnotherWay(WayResult result, Way way, string[] encoder, CancellationToken cancel)
    {
        _mayGoOn();
        await _run.ToTheEnd(["-stream_loop", "60", "-i", Film("1080p"), "-c", "copy", "-y", Film("long")], Making, cancel).ConfigureAwait(false);
        var straight = await Pace([.. way.Open, .. way.Decode, "-i", Film("long")], [], way.Shrink(), encoder, cancel, true).ConfigureAwait(false);
        if (straight.Ok)
        {
            result.Paces["1080p"] = new Pace(straight.Speed, straight.CpuLoad);
            result.Failed["loop"] = result.Failed["1080p"];
            result.Failed.Remove("1080p");
            return;
        }

        result.Failed["1080p"] = LastWords(straight.Log);
        await Measure(result, "720p", way, "1080p", way.Shrink().Replace("w=1920:h=1080", "w=1280:h=720", StringComparison.Ordinal), encoder, cancel).ConfigureAwait(false);
    }

    private async Task<bool> Measure(WayResult result, string what, Way way, string film, string filter, string[] encoder, CancellationToken cancel)
    {
        var run = await Pace([.. way.Open, .. way.Decode, "-stream_loop", "-1", "-i", Film(film)], [], filter, encoder, cancel, true).ConfigureAwait(false);
        if (run.Ok)
        {
            result.Paces[what] = new Pace(run.Speed, run.CpuLoad);
        }
        else
        {
            result.Failed[what] = LastWords(run.Log);
        }

        return run.Ok;
    }

    private Task<Run> Pace(string[] input, string[] before, string filter, string[] encoder, CancellationToken cancel, bool looped = false)
        => _run.ForAWhile([.. before, .. looped ? Array.Empty<string>() : ["-stream_loop", "-1"], .. input, "-vf", filter, .. encoder, "-b:v", "8M", "-maxrate", "8M", "-bufsize", "16M", "-f", "null", "-"], _pace, cancel);

    private static string[] Encoder(Way way, string codec, bool lowPower)
        => ["-c:v", $"{codec}_{way.Method}", .. lowPower ? ["-low_power", "1"] : Array.Empty<string>(), "-b:v", "8M", "-maxrate", "8M"];

    private static double Likeness(string log)
    {
        var m = Ssim().Match(log);
        return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    // The line that says what went wrong, without the addresses in memory.
    private static string LastWords(string log)
    {
        var lines = log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var trouble = lines.Where(l => Trouble().IsMatch(l)).Select(l => Address().Replace(l, string.Empty)).Distinct().Take(4).ToList();
        var line = trouble.Count > 0 ? string.Join(" | ", trouble) : lines.LastOrDefault() ?? string.Empty;
        return line.Length > 500 ? line[..500] : line;
    }

    [GeneratedRegex(@"All:([0-9.]+)")]
    private static partial Regex Ssim();

    [GeneratedRegex(@"YAVG=([0-9.]+)")]
    private static partial Regex Light();

    [GeneratedRegex("fail|error|cannot|can't|denied|not found|no such|invalid|unsupported|not supported", RegexOptions.IgnoreCase)]
    private static partial Regex Trouble();

    [GeneratedRegex(@" @ 0x[0-9a-f]+")]
    private static partial Regex Address();

    private string Film(string name) => Path.Combine(_folder, name + ".mkv");

    private void Step(string what)
    {
        _mayGoOn();
        _progress(what, Math.Min(0.99, (double)_step++ / _steps));
    }
}
