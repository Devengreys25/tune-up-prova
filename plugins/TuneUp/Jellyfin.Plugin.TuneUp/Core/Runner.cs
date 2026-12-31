using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>How a run of ffmpeg went.</summary>
/// <param name="Ok">Whether it did what it was asked.</param>
/// <param name="Log">What ffmpeg said (the end of it).</param>
/// <param name="Speed">Seconds of film per second of clock, for the timed runs.</param>
/// <param name="CpuLoad">How much of the whole processor it took, 0 to 1.</param>
public sealed record Run(bool Ok, string Log, double Speed = 0, double CpuLoad = 0);

/// <summary>Runs ffmpeg. The tests put a pretend computer in its place.</summary>
public interface IRunner
{
    /// <summary>Runs ffmpeg to the end.</summary>
    /// <param name="args">Its arguments.</param>
    /// <param name="limit">After this long it is stopped, and it counts as failed.</param>
    /// <param name="cancel">Cancellation.</param>
    /// <returns>How it went.</returns>
    Task<Run> ToTheEnd(IReadOnlyList<string> args, TimeSpan limit, CancellationToken cancel);

    /// <summary>Lets ffmpeg convert for a while, stops it and says how fast it went.</summary>
    /// <param name="args">Its arguments: the input must not end by itself.</param>
    /// <param name="time">How long.</param>
    /// <param name="cancel">Cancellation.</param>
    /// <returns>How it went.</returns>
    Task<Run> ForAWhile(IReadOnlyList<string> args, TimeSpan time, CancellationToken cancel);
}

/// <summary>The real one, with the ffmpeg Jellyfin uses.</summary>
public sealed class FfmpegRunner : IRunner
{
    private const int LogSize = 12000;
    private readonly string _ffmpeg;

    /// <summary>Initializes a new instance of the <see cref="FfmpegRunner"/> class.</summary>
    /// <param name="ffmpeg">Path of ffmpeg.</param>
    public FfmpegRunner(string ffmpeg) => _ffmpeg = ffmpeg;

    /// <inheritdoc />
    public Task<Run> ToTheEnd(IReadOnlyList<string> args, TimeSpan limit, CancellationToken cancel) => Go(args, limit, false, cancel);

    /// <inheritdoc />
    public Task<Run> ForAWhile(IReadOnlyList<string> args, TimeSpan time, CancellationToken cancel) => Go(args, time, true, cancel);

    private async Task<Run> Go(IReadOnlyList<string> args, TimeSpan time, bool timed, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(_ffmpeg)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        // The same two choices Jellyfin makes for AMD, so that the test is about what Jellyfin will really do.
        start.Environment["AMD_DEBUG"] = "noefc";
        foreach (var a in new[] { "-hide_banner", "-nostdin", "-nostats", "-progress", "pipe:1", "-stats_period", "0.25" })
        {
            start.ArgumentList.Add(a);
        }

        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }

        var log = new StringBuilder();
        var clock = Stopwatch.StartNew();
        double firstClock = -1, firstFilm = 0, lastClock = 0, lastFilm = 0;
        TimeSpan firstCpu = default, lastCpu = default;
        using var process = new Process { StartInfo = start };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (log)
                {
                    log.AppendLine(e.Data);
                    if (log.Length > LogSize)
                    {
                        log.Remove(0, log.Length - LogSize);
                    }
                }
            }
        };
        process.OutputDataReceived += (_, e) =>
        {
            // The time spent getting ready doesn't count: it happens once per film, not all along.
            if (e.Data is null || !e.Data.StartsWith("out_time_us=", StringComparison.Ordinal)
                || !double.TryParse(e.Data.AsSpan(12), NumberStyles.Float, CultureInfo.InvariantCulture, out var us) || us <= 0)
            {
                return;
            }

            var cpu = Cpu(process);
            if (firstClock < 0)
            {
                (firstClock, firstFilm, firstCpu) = (clock.Elapsed.TotalSeconds, us / 1e6, cpu);
            }

            (lastClock, lastFilm, lastCpu) = (clock.Elapsed.TotalSeconds, us / 1e6, cpu);
        };

        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new Run(false, ex.Message);
        }

        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        var stopped = false;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            limit.CancelAfter(time);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                stopped = true;
                Kill(process);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        cancel.ThrowIfCancellationRequested();
        string said;
        lock (log)
        {
            said = log.ToString();
        }

        if (!timed)
        {
            return new Run(!stopped && process.ExitCode == 0, said);
        }

        var took = lastClock - firstClock;
        var speed = took > 0.5 ? (lastFilm - firstFilm) / took : 0;
        return new Run((stopped || process.ExitCode == 0) && speed > 0, said, speed, took > 0.5 ? Math.Min(1, (lastCpu - firstCpu).TotalSeconds / took / Environment.ProcessorCount) : 0);
    }

    private static TimeSpan Cpu(Process process)
    {
        try
        {
            process.Refresh();
            return process.TotalProcessorTime;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return default;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }
}
