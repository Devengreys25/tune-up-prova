using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>A speed measured on this computer.</summary>
/// <param name="Speed">Seconds of film per second.</param>
/// <param name="CpuLoad">How much of the processor it took, 0 to 1.</param>
public sealed record Pace(double Speed, double CpuLoad);

/// <summary>What a way of converting can do, tried and not guessed.</summary>
public sealed class WayResult
{
    /// <summary>Gets or sets none (the processor), qsv, vaapi or nvenc.</summary>
    public string Method { get; set; } = "none";

    /// <summary>Gets or sets the device.</summary>
    public string Node { get; set; } = string.Empty;

    /// <summary>Gets or sets who made the chip.</summary>
    public string Vendor { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether it produces H.264, which every device plays.</summary>
    public bool Works { get; set; }

    /// <summary>Gets or sets the last useful line ffmpeg said, when it doesn't work.</summary>
    public string Why { get; set; } = string.Empty;

    /// <summary>Gets or sets the formats read well: h264, hevc, hevc10, vp9, vp910, av1, mpeg2video, vp8.</summary>
    public List<string> Reads { get; set; } = new();

    /// <summary>Gets or sets the formats that could be tried.</summary>
    public List<string> Tried { get; set; } = new();

    /// <summary>Gets or sets the formats written well: h264, hevc, av1, and h264lp, hevclp for Intel's low power mode.</summary>
    public List<string> Writes { get; set; } = new();

    /// <summary>Gets or sets the speeds: 1080p, 4k, and hdr with the way it was done (hdr-opencl, hdr-vpp, hdr-cuda, hdr-cpu).</summary>
    public Dictionary<string, Pace> Paces { get; set; } = new();

    /// <summary>Gets or sets what ffmpeg said about the measures that didn't work.</summary>
    public Dictionary<string, string> Failed { get; set; } = new();

    /// <summary>Gets or sets how many films it really converted at the same time without falling behind: 1080p, 4k or hdr. Only for the best way.</summary>
    public Dictionary<string, int> Together { get; set; } = new();
}

/// <summary>A setting to change.</summary>
/// <param name="Key">Its name in Jellyfin.</param>
/// <param name="From">What it is now.</param>
/// <param name="To">What it should be.</param>
/// <param name="Reason">Why, as a name the page turns into words.</param>
/// <param name="Optional">Whether it is a matter of taste: it isn't ticked.</param>
public sealed record Change(string Key, string From, string To, string Reason, bool Optional = false);

/// <summary>Something the person should know, that no setting can fix.</summary>
/// <param name="Kind">Which, as a name the page turns into words.</param>
/// <param name="Detail">The device or the method it is about.</param>
public sealed record Notice(string Kind, string Detail = "");

/// <summary>A whole check.</summary>
public sealed class Report
{
    /// <summary>Gets or sets when.</summary>
    public DateTime When { get; set; }

    /// <summary>Gets or sets the computer.</summary>
    public Machine Machine { get; set; } = new();

    /// <summary>Gets or sets everything that was tried, the processor first.</summary>
    public List<WayResult> Ways { get; set; } = new();

    /// <summary>Gets or sets the method chosen.</summary>
    public string Best { get; set; } = "none";

    /// <summary>Gets or sets the device chosen.</summary>
    public string BestNode { get; set; } = string.Empty;

    /// <summary>Gets or sets the preset for the processor, when it has to do the work: slower ones look better.</summary>
    public string Preset { get; set; } = "auto";

    /// <summary>Gets or sets the folder of the films being converted.</summary>
    public Disk? Disk { get; set; }

    /// <summary>Gets or sets what to change.</summary>
    public List<Change> Changes { get; set; } = new();

    /// <summary>Gets or sets what to know.</summary>
    public List<Notice> Notices { get; set; } = new();
}
