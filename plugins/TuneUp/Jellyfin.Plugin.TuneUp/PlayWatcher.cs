using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TuneUp.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TuneUp;

/// <summary>Listens to what is playing and counts why it is converted. It keeps the app and the reason: no titles, no people, no device names.</summary>
public sealed class PlayWatcher : IHostedService
{
    private readonly ISessionManager _sessions;
    private readonly ILogger<PlayWatcher> _logger;
    private readonly string _file;
    private readonly Lock _lock = new();
    private PlayLog _log;

    /// <summary>Initializes a new instance of the <see cref="PlayWatcher"/> class.</summary>
    /// <param name="sessions">Jellyfin's sessions.</param>
    /// <param name="paths">Where Jellyfin keeps its data.</param>
    /// <param name="logger">Logger.</param>
    public PlayWatcher(ISessionManager sessions, IApplicationPaths paths, ILogger<PlayWatcher> logger)
    {
        _sessions = sessions;
        _logger = logger;
        _file = Path.Combine(paths.DataPath, "tuneup", "plays.json");
        _log = new PlayLog(Load());
    }

    /// <summary>The counts, the app with most conversions first.</summary>
    /// <returns>A copy.</returns>
    public List<AppPlays> Apps()
    {
        lock (_lock)
        {
            return JsonSerializer.Deserialize<List<AppPlays>>(JsonSerializer.Serialize(_log.Apps.OrderByDescending(a => a.Picture).ThenByDescending(a => a.Watched)))!;
        }
    }

    /// <summary>Starts again from nothing.</summary>
    public void Forget()
    {
        lock (_lock)
        {
            _log = new PlayLog([]);
            File.Delete(_file);
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackProgress += OnProgress;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sessions.PlaybackProgress -= OnProgress;
        return Task.CompletedTask;
    }

    private void OnProgress(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            if (Plugin.Instance?.Configuration.CountReasons == false || e.Item is not Video || e.Session is not { } session)
            {
                return;
            }

            var converting = session.PlayState?.PlayMethod is PlayMethod.Transcode or PlayMethod.DirectStream;
            var info = converting ? session.TranscodingInfo : null;
            var play = string.IsNullOrEmpty(e.PlaySessionId) ? session.DeviceId + e.Item.Id : e.PlaySessionId;

            // In a browser the "device" is the browser's name, and each one reads different formats.
            var app = session.Client ?? "?";
            if (app == "Jellyfin Web" && Browser(session.DeviceName) is { } browser)
            {
                app += " (" + browser + ")";
            }

            var reasons = info is null ? [] : info.TranscodeReasons.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(r => r != "0");
            lock (_lock)
            {
                if (_log.Tell(play, app, converting, session.PlayState?.PlayMethod == PlayMethod.DirectStream ? true : info?.IsVideoDirect, reasons, DateTime.UtcNow))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                    File.WriteAllText(_file + ".new", JsonSerializer.Serialize(_log.Apps));
                    File.Move(_file + ".new", _file, true);
                }
            }
        }
        catch (Exception ex)
        {
            // Counting must never get in the way of a film.
            _logger.LogWarning(ex, "Tune Up: a play wasn't counted");
        }
    }

    // Only names of browsers: the person may have written anything there.
    private static string? Browser(string? device)
        => new[] { "Edge", "Opera", "Firefox", "Safari", "Chrome" }.FirstOrDefault(b => device?.Contains(b, StringComparison.OrdinalIgnoreCase) == true);

    private List<AppPlays> Load()
    {
        try
        {
            return File.Exists(_file) ? JsonSerializer.Deserialize<List<AppPlays>>(File.ReadAllText(_file)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
