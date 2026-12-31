using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>Turns what the tests found into settings. It advises only what was seen working on this computer.</summary>
public static class Advisor
{
    /// <summary>Below this speed a film stops now and then: 1 is just in time.</summary>
    public const double Comfortable = 1.5;

    // Two ways this close are the same: then the one Jellyfin prefers wins.
    private const double Close = 0.85;

    private static readonly string[] Codecs = ["h264", "hevc", "mpeg2video", "vp8", "vp9", "av1"];

    /// <summary>Decides.</summary>
    /// <param name="machine">The computer.</param>
    /// <param name="ways">What the tests found, the processor first.</param>
    /// <param name="preset">The preset the processor holds.</param>
    /// <param name="now">Jellyfin's settings today, by name.</param>
    /// <param name="ownFfmpeg">Whether ffmpeg is the one made by Jellyfin.</param>
    /// <param name="disk">The folder of the films being converted.</param>
    /// <returns>The report.</returns>
    public static Report Decide(Machine machine, List<WayResult> ways, string preset, IReadOnlyDictionary<string, string> now, bool ownFfmpeg, Disk? disk = null)
    {
        var cpu = ways[0];
        var best = Best(ways);
        var report = new Report { When = DateTime.UtcNow, Machine = machine, Ways = ways, Best = best.Method, BestNode = best.Node, Preset = preset, Disk = disk };

        void Set(string key, string to, string reason, bool optional = false)
        {
            if (now.TryGetValue(key, out var from) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            {
                report.Changes.Add(new Change(key, from, to, reason, optional));
            }
        }

        Space(report, disk, Set);

        // What couldn't be tried isn't judged: a setting that may well be working must not be turned off.
        var today = now.TryGetValue("HardwareAccelerationType", out var m) ? m : "none";
        if (NotTried(machine, today))
        {
            report.Notices.Add(new Notice("notTriedHere", today));
            return report;
        }

        if (best.Method == "none" && machine.Gpus.Any(g => !g.CanOpen))
        {
            // The chip is there and only the permission is missing: that comes first, then a new check.
        }
        else if (best.Method == "none")
        {
            Set("HardwareAccelerationType", "none", machine.Gpus.Count == 0 && !machine.Nvidia ? "noChip" : "chipFails");
            Set("EncoderPreset", preset, preset == "auto" ? "presetAuto" : "presetSlow");
            if (cpu.Paces.TryGetValue("hdr-cpu", out var colours))
            {
                Set("EnableTonemapping", Yes(colours.Speed >= 1), colours.Speed >= 1 ? "hdrWorks" : "hdrTooSlow");
            }
        }
        else
        {
            Set("HardwareAccelerationType", best.Method, "chipWorks");
            if (best.Method == "qsv")
            {
                Set("QsvDevice", best.Node, "device");

                // It was tried this way, and Dolby Vision needs it.
                Set("PreferSystemNativeHwDecoder", "true", "nativeDecoder");
            }
            else if (best.Method == "vaapi")
            {
                Set("VaapiDevice", best.Node, "device");
            }

            Set("EnableHardwareEncoding", "true", "chipWorks");
            Reading(best, now, Set);
            if (best.Vendor == "intel")
            {
                LowPower(best, "h264", "EnableIntelLowPowerH264HwEncoder", Set);
                LowPower(best, "hevc", "EnableIntelLowPowerHevcHwEncoder", Set);
            }

            Colours(best, Set);
            if (best.Writes.Contains("hevc") || best.Writes.Contains("hevclp"))
            {
                Set("AllowHevcEncoding", "true", "hevcOut", true);
            }
            else
            {
                Set("AllowHevcEncoding", "false", "hevcNoOut");
            }

            if (best.Writes.Contains("av1"))
            {
                Set("AllowAv1Encoding", "true", "av1Out", true);
            }
            else
            {
                Set("AllowAv1Encoding", "false", "av1NoOut");
            }
        }

        Notices(report, best, cpu, ownFfmpeg);
        return report;
    }

    // A long film at good quality takes up to 20 GB once converted; a few people watching, a few times that.
    private static void Space(Report report, Disk? disk, Action<string, string, string, bool> set)
    {
        if (disk is null)
        {
            return;
        }

        if (!disk.CanWrite)
        {
            report.Notices.Add(new Notice("diskNoWrite", disk.Path));
            return;
        }

        if (disk.FreeGb is > 0 and < 5)
        {
            report.Notices.Add(new Notice("diskFull", disk.Path));
        }

        if (!disk.Memory && disk.WriteMb is > 0 and < 30)
        {
            report.Notices.Add(new Notice("diskSlow", disk.Path));
        }

        // Without the pause the film gets far ahead of who is watching, and the cleaning can't help much.
        if (disk.Memory || disk.FreeGb is > 0 and < 60)
        {
            set("EnableThrottling", "true", disk.Memory ? "pauseMemory" : "pauseSpace", false);
            set("EnableSegmentDeletion", "true", disk.Memory ? "cleanMemory" : "cleanSpace", false);
        }
        else
        {
            set("EnableThrottling", "true", "pauseLight", true);
        }
    }

    private static bool NotTried(Machine machine, string method)
        => method is not ("none" or "qsv" or "vaapi" or "nvenc") || (machine.System != "linux" && (method is "qsv" or "vaapi"));

    private static string Yes(bool value) => value ? "true" : "false";

    /// <summary>The best way.</summary>
    /// <param name="ways">What the tests found, the processor first.</param>
    /// <returns>Which.</returns>
    public static WayResult Best(List<WayResult> ways)
    {
        var best = ways[0];
        // A measure that is missing isn't a chip that is slow: another one speaks for it.
        foreach (var way in ways.Skip(1).Where(w => w.Works && Speed(w, "1080p", "720p", "4k") >= 1))
        {
            // A chip leaves the processor free, so it wins unless it can't keep up and the processor can.
            if (best.Method == "none")
            {
                var what = new[] { "1080p", "720p", "4k" }.First(w => way.Paces.ContainsKey(w));
                if (Speed(way, what) >= Comfortable || Speed(way, what) >= Speed(best, what == "720p" ? "1080p" : what))
                {
                    best = way;
                }

                continue;
            }

            // Then who reads more formats, then who is clearly faster with the heaviest films. Otherwise the first: Jellyfin prefers it.
            if (way.Reads.Count > best.Reads.Count || (way.Reads.Count == best.Reads.Count && Speed(best, "4k", "1080p") < Speed(way, "4k", "1080p") * Close))
            {
                best = way;
            }
        }

        return best;
    }

    private static double Speed(WayResult way, params string[] what)
        => what.Select(w => way.Paces.TryGetValue(w, out var p) ? p.Speed : 0).FirstOrDefault(s => s > 0);

    private static void Reading(WayResult best, IReadOnlyDictionary<string, string> now, Action<string, string, string, bool> set)
    {
        var list = now.TryGetValue("HardwareDecodingCodecs", out var today) ? today.Split(',', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();

        // What couldn't be tried (VC-1, or a format this ffmpeg can't write) stays as the person left it.
        var chosen = list.Where(c => !best.Tried.Contains(c)).Concat(best.Reads.Where(r => Codecs.Contains(r))).Distinct().Order(StringComparer.Ordinal);
        var to = string.Join(',', chosen);
        if (to != string.Join(',', list.Order(StringComparer.Ordinal)))
        {
            set("HardwareDecodingCodecs", to, "reads", false);
        }

        if (best.Tried.Contains("hevc10") && best.Reads.Contains("hevc"))
        {
            set("EnableDecodingColorDepth10Hevc", Yes(best.Reads.Contains("hevc10")), "tenBit", false);
        }

        if (best.Tried.Contains("vp910") && best.Reads.Contains("vp9"))
        {
            set("EnableDecodingColorDepth10Vp9", Yes(best.Reads.Contains("vp910")), "tenBit", false);
        }
    }

    // On only where the normal way doesn't work, off where it is the one that doesn't. If both do, the person's choice stays.
    private static void LowPower(WayResult best, string codec, string key, Action<string, string, string, bool> set)
    {
        var normal = best.Writes.Contains(codec);
        var low = best.Writes.Contains(codec + "lp");
        if (low && !normal)
        {
            set(key, "true", "lowPowerOnly", false);
        }
        else if (!low)
        {
            set(key, "false", "lowPowerFails", false);
        }
    }

    private static void Colours(WayResult best, Action<string, string, string, bool> set)
    {
        var own = best.Paces.Where(p => p.Key is "hdr-opencl" or "hdr-cuda").Select(p => p.Value.Speed).FirstOrDefault();
        var vpp = Speed(best, "hdr-vpp");
        if (own >= 1)
        {
            set("EnableTonemapping", "true", "hdrWorks", false);
        }
        else if (vpp >= 1)
        {
            set("EnableVppTonemapping", "true", "hdrVpp", false);
        }

        // AMD can also go through Vulkan, which isn't tried here: "didn't work" would be a guess, so nothing is turned off.
        if (vpp <= 0 && best.Vendor == "intel")
        {
            set("EnableVppTonemapping", "false", "hdrVppFails", false);
        }
    }

    private static void Notices(Report report, WayResult best, WayResult cpu, bool ownFfmpeg)
    {
        var machine = report.Machine;
        foreach (var gpu in machine.Gpus.Where(g => !g.CanOpen))
        {
            report.Notices.Add(new Notice(machine.Container ? "noPermissionContainer" : "noPermission", gpu.Node));
        }

        foreach (var way in report.Ways.Skip(1).Where(w => !w.Works && w.Method != "none"))
        {
            // Windows always gets a try with NVIDIA: that it isn't there is no news. One method failing while the other works isn't either.
            if (best.Method == "none" && !(machine.System == "windows" && way.Method == "nvenc"))
            {
                report.Notices.Add(new Notice("chipFails", way.Method));
            }
        }

        if (machine.System == "linux" && machine.Gpus.Count == 0 && !machine.Nvidia)
        {
            report.Notices.Add(new Notice(machine.Container ? "noChipContainer" : "noChip"));
        }

        if (machine.System is not "linux" && best.Method == "none")
        {
            report.Notices.Add(new Notice("notTriedHere", machine.System));
        }

        if (best.Method != "none" && best.Failed.ContainsKey("1080p"))
        {
            report.Notices.Add(new Notice("fullHdUnsure", best.Method));
        }

        if (!ownFfmpeg)
        {
            report.Notices.Add(new Notice("otherFfmpeg"));
        }

        // With a chip that only lacks the permission, what the processor can't do isn't the last word.
        if (best.Method == "none" && machine.Gpus.All(g => g.CanOpen) && Speed(cpu, "4k") < 1)
        {
            report.Notices.Add(new Notice(Speed(cpu, "1080p") < 1 ? "tooSlow" : "no4k"));
        }
    }
}
