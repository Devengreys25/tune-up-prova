using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TuneUp.Core;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TuneUp;

/// <summary>One check at a time: it starts only when asked, and changes a setting only when asked.</summary>
public sealed class TuneService : IDisposable
{
    private const string Key = "encoding";
    private readonly IServerConfigurationManager _config;
    private readonly IMediaEncoder _encoder;
    private readonly ISessionManager _sessions;
    private readonly ILogger<TuneService> _logger;
    private readonly string _folder;
    private readonly Lock _lock = new();
    private CancellationTokenSource? _running;
    private string _doing = string.Empty;
    private double _progress;
    private string _ended = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="TuneService"/> class.</summary>
    /// <param name="config">Jellyfin's settings.</param>
    /// <param name="encoder">Knows where ffmpeg is.</param>
    /// <param name="sessions">Knows whether someone is watching.</param>
    /// <param name="logger">Logger.</param>
    public TuneService(IServerConfigurationManager config, IMediaEncoder encoder, ISessionManager sessions, ILogger<TuneService> logger)
    {
        _config = config;
        _encoder = encoder;
        _sessions = sessions;
        _logger = logger;
        _folder = Path.Combine(config.ApplicationPaths.DataPath, "tuneup");
    }

    private string ReportFile => Path.Combine(_folder, "report.json");

    private string BeforeFile => Path.Combine(_folder, "before.json");

    /// <summary>What the page shows.</summary>
    /// <returns>The state.</returns>
    public object Status()
    {
        lock (_lock)
        {
            var report = Load<Report>(ReportFile);
            var now = EncodingSettings.Read(Options());
            return new
            {
                Running = _running is not null,
                Doing = _doing,
                Progress = _progress,
                Ended = _ended,
                Report = report,

                // The settings may have changed since the check: what is already right isn't to do any more.
                ToDo = report?.Changes.Where(c => now.TryGetValue(c.Key, out var v) && !string.Equals(v, c.To, StringComparison.OrdinalIgnoreCase)).Select(c => c.Key) ?? [],
                CanUndo = File.Exists(BeforeFile)
            };
        }
    }

    /// <summary>Starts a check.</summary>
    /// <returns>Nothing when it started, otherwise why it didn't: running or watching.</returns>
    public string? Start()
    {
        lock (_lock)
        {
            if (_running is not null)
            {
                return "running";
            }

            if (Watching())
            {
                return "watching";
            }

            (_running, _doing, _progress, _ended) = (new CancellationTokenSource(), "making", 0, string.Empty);
            var token = _running.Token;
            _ = Task.Run(() => Check(token), CancellationToken.None);
            return null;
        }
    }

    /// <summary>Stops the check.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _running?.Cancel();
        }
    }

    /// <summary>Changes the settings the person chose, and remembers how they were.</summary>
    /// <param name="keys">Their names.</param>
    /// <returns>How many changed.</returns>
    public int Apply(IReadOnlyCollection<string> keys)
    {
        lock (_lock)
        {
            var options = Copy(Options());
            var now = EncodingSettings.Read(options);

            // Only what the last check advised: the page sends names, never values.
            var changes = (Load<Report>(ReportFile)?.Changes ?? []).Where(c => keys.Contains(c.Key) && now.ContainsKey(c.Key) && !string.Equals(now[c.Key], c.To, StringComparison.OrdinalIgnoreCase)).ToList();
            if (changes.Count == 0)
            {
                return 0;
            }

            // How they were before Tune Up ever touched them: a second go doesn't lose the first values.
            var before = Load<Dictionary<string, Touched>>(BeforeFile) ?? [];
            foreach (var c in changes)
            {
                var was = before.TryGetValue(c.Key, out var first) && string.Equals(first.Now, now[c.Key], StringComparison.OrdinalIgnoreCase) ? first.Was : now[c.Key];
                before[c.Key] = new Touched(was, c.To);
                EncodingSettings.Write(options, c.Key, c.To);
            }

            Save(BeforeFile, before);
            _config.SaveConfiguration(Key, options);
            _logger.LogInformation("Tune Up: changed {Settings}", string.Join(", ", changes.Select(c => $"{c.Key}: {now[c.Key]} -> {c.To}")));
            return changes.Count;
        }
    }

    /// <summary>Puts back the settings as they were. One the person changed by hand since then is left alone.</summary>
    /// <returns>How many went back.</returns>
    public int Undo()
    {
        lock (_lock)
        {
            var before = Load<Dictionary<string, Touched>>(BeforeFile) ?? [];
            var options = Copy(Options());
            var now = EncodingSettings.Read(options);
            var back = before.Where(b => now.TryGetValue(b.Key, out var v) && string.Equals(v, b.Value.Now, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var b in back)
            {
                EncodingSettings.Write(options, b.Key, b.Value.Was);
            }

            if (back.Count > 0)
            {
                _config.SaveConfiguration(Key, options);
                _logger.LogInformation("Tune Up: put back {Settings}", string.Join(", ", back.Select(b => b.Key)));
            }

            File.Delete(BeforeFile);
            return back.Count;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            _running?.Cancel();
        }
    }

    private static T? Load<T>(string path)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Save(string path, object what)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(what));
        File.Move(path + ".new", path, true);
    }

    private EncodingOptions Options() => _config.GetConfiguration<EncodingOptions>(Key);

    // Changed on a copy: if saving fails, Jellyfin keeps working with the settings it had.
    private static EncodingOptions Copy(EncodingOptions options) => JsonSerializer.Deserialize<EncodingOptions>(JsonSerializer.Serialize(options))!;

    private bool Watching()
    {
        try
        {
            return _sessions.Sessions.Any(s => s.NowPlayingItem is not null);
        }
        catch (InvalidOperationException)
        {
            return false; // the list changed while it was read: asked again before the next test
        }
    }

    private async Task Check(CancellationToken cancel)
    {
        var films = Path.Combine(_config.ApplicationPaths.CachePath, "tuneup");
        var ended = "done";
        try
        {
            if (Directory.Exists(films))
            {
                Directory.Delete(films, true);
            }

            Directory.CreateDirectory(films);
            var machine = Machine.Read();
            var prober = new Prober(
                new FfmpegRunner(_encoder.EncoderPath),
                films,
                TimeSpan.FromSeconds(8),
                (what, how) => (_doing, _progress) = (what, how),
                () =>
                {
                    // Whoever is watching comes first, and the measures would be wrong anyway.
                    if (Watching())
                    {
                        throw new WatchingException();
                    }
                });
            var (ways, preset) = await prober.Go(machine, cancel).ConfigureAwait(false);
            var version = await new FfmpegRunner(_encoder.EncoderPath).ToTheEnd(["-f", "lavfi", "-i", "nullsrc=d=0.1", "-vf", "tonemapx", "-f", "null", "-"], TimeSpan.FromSeconds(20), cancel).ConfigureAwait(false);
            var disk = Disk.Try(Options().TranscodingTempPath is { Length: > 0 } chosen ? chosen : Path.Combine(_config.ApplicationPaths.CachePath, "transcodes"));
            var own = !version.Log.Contains("No such filter", StringComparison.OrdinalIgnoreCase);
            lock (_lock)
            {
                Save(ReportFile, Advisor.Decide(machine, ways, preset, EncodingSettings.Read(Options()), own, disk));
            }
        }
        catch (WatchingException)
        {
            ended = "watching";
        }
        catch (OperationCanceledException)
        {
            ended = "stopped";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tune Up: the check failed");
            ended = "failed";
        }
        finally
        {
            try
            {
                Directory.Delete(films, true);
            }
            catch (IOException)
            {
                // The next check clears it.
            }

            lock (_lock)
            {
                _running?.Dispose();
                (_running, _ended) = (null, ended);
            }
        }
    }

    /// <summary>A setting Tune Up changed.</summary>
    /// <param name="Was">Before.</param>
    /// <param name="Now">After.</param>
    private sealed record Touched(string Was, string Now);

    private sealed class WatchingException : Exception
    {
    }
}
