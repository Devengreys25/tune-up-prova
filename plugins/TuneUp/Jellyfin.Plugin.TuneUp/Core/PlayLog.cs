using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>What happened to the films watched with one app. No titles, no people, no device names.</summary>
public sealed class AppPlays
{
    /// <summary>Gets or sets the app, such as "Jellyfin Android TV".</summary>
    public string App { get; set; } = string.Empty;

    /// <summary>Gets or sets how many were watched.</summary>
    public int Watched { get; set; }

    /// <summary>Gets or sets how many had the picture converted: the heavy work.</summary>
    public int Picture { get; set; }

    /// <summary>Gets or sets how many had only the sound or the container changed: light work, the picture stays the original.</summary>
    public int Light { get; set; }

    /// <summary>Gets or sets why the picture was converted: subtitles, limit, video, hdr, audio, container, other.</summary>
    public Dictionary<string, int> Why { get; set; } = new();

    /// <summary>Gets or sets why the light work was needed.</summary>
    public Dictionary<string, int> WhyLight { get; set; } = new();
}

/// <summary>Counts why films are converted. A film counts once, after it has been playing for a little: trying and leaving doesn't.</summary>
public sealed class PlayLog
{
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);
    private readonly Dictionary<string, DateTime> _first = new();
    private readonly HashSet<string> _counted = new();

    /// <summary>Initializes a new instance of the <see cref="PlayLog"/> class.</summary>
    /// <param name="apps">What was counted before.</param>
    public PlayLog(IEnumerable<AppPlays> apps) => Apps = apps.ToList();

    /// <summary>Gets the counts.</summary>
    public List<AppPlays> Apps { get; }

    /// <summary>One of Jellyfin's reasons in a few plain groups.</summary>
    /// <param name="reason">Jellyfin's name for it.</param>
    /// <returns>The group.</returns>
    public static string Group(string reason) => reason switch
    {
        "SubtitleCodecNotSupported" => "subtitles",
        "ContainerBitrateExceedsLimit" or "VideoBitrateNotSupported" or "AudioBitrateNotSupported" => "limit",
        "VideoRangeTypeNotSupported" => "hdr",
        "ContainerNotSupported" or "VideoCodecTagNotSupported" or "StreamCountExceedsLimit" => "container",
        "DirectPlayError" => "error",
        _ when reason.StartsWith("Audio", StringComparison.Ordinal) || reason is "SecondaryAudioNotSupported" or "UnknownAudioStreamInfo" => "audio",
        _ when reason.StartsWith("Video", StringComparison.Ordinal) || reason is "RefFramesNotSupported" or "AnamorphicVideoNotSupported" or "InterlacedVideoNotSupported" or "UnknownVideoStreamInfo" => "video",
        _ => "other"
    };

    /// <summary>Tells how a film is playing. It is told every few seconds.</summary>
    /// <param name="play">Which play it is: kept in memory only.</param>
    /// <param name="app">The app.</param>
    /// <param name="converting">Whether Jellyfin says it is changing the film.</param>
    /// <param name="pictureStays">Whether the picture is the original; nothing when Jellyfin doesn't know yet.</param>
    /// <param name="reasons">Jellyfin's reasons.</param>
    /// <param name="now">The time.</param>
    /// <returns>Whether something was counted.</returns>
    public bool Tell(string play, string app, bool converting, bool? pictureStays, IEnumerable<string> reasons, DateTime now)
    {
        if (_counted.Contains(play))
        {
            return false;
        }

        if (!_first.TryGetValue(play, out var first))
        {
            // Plays that ended before being counted.
            foreach (var old in _first.Where(f => now - f.Value > TimeSpan.FromDays(1)).Select(f => f.Key).ToList())
            {
                _first.Remove(old);
            }

            _first[play] = now;
            return false;
        }

        if (now - first < Settled || (converting && pictureStays is null && now - first < Patience))
        {
            return false;
        }

        _first.Remove(play);
        if (_counted.Count > 2000)
        {
            _counted.Clear();
        }

        _counted.Add(play);
        var entry = Apps.FirstOrDefault(a => a.App == app);
        if (entry is null)
        {
            Apps.Add(entry = new AppPlays { App = app });
        }

        entry.Watched++;
        if (!converting)
        {
            return true;
        }

        var light = pictureStays == true;
        var why = light ? entry.WhyLight : entry.Why;
        if (light)
        {
            entry.Light++;
        }
        else
        {
            entry.Picture++;
        }

        // Each group once per film, whatever the number of reasons in it.
        foreach (var group in reasons.Select(Group).DefaultIfEmpty("other").Distinct())
        {
            why[group] = why.GetValueOrDefault(group) + 1;
        }

        return true;
    }
}
