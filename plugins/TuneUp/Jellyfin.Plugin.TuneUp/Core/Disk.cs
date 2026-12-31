using System;
using System.Diagnostics;
using System.IO;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>The folder converted films go through while someone watches.</summary>
/// <param name="Path">Which.</param>
/// <param name="FreeGb">Free space.</param>
/// <param name="WriteMb">How many MB a second it writes, or 0 when it couldn't be tried.</param>
/// <param name="Memory">Whether it is in memory and not on a disk.</param>
/// <param name="CanWrite">Whether Jellyfin may write there.</param>
public sealed record Disk(string Path, double FreeGb, double WriteMb, bool Memory, bool CanWrite)
{
    private const int Piece = 4 * 1024 * 1024;

    /// <summary>Tries it: it writes a file for a few seconds at most, and removes it.</summary>
    /// <param name="path">The folder.</param>
    /// <returns>What it found.</returns>
    public static Disk Try(string path)
    {
        var folder = path;
        while (!Directory.Exists(folder) && System.IO.Path.GetDirectoryName(folder) is { Length: > 0 } up)
        {
            folder = up;
        }

        double free = 0;
        var memory = false;
        try
        {
            var drive = new DriveInfo(folder);
            free = drive.AvailableFreeSpace / 1e9;
            memory = drive.DriveFormat is "tmpfs" or "ramfs";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Not every system says it.
        }

        var file = System.IO.Path.Combine(folder, "tuneup-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            // What can't be squeezed, so that a disk that compresses isn't flattered.
            var data = new byte[Piece];
            Random.Shared.NextBytes(data);
            long written = 0;
            var clock = Stopwatch.StartNew();
            using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                // Never more than a tenth of what is free.
                while (clock.Elapsed.TotalSeconds < 4 && written < 512L * 1024 * 1024 && (free <= 0 || written < free * 1e8))
                {
                    stream.Write(data);
                    stream.Flush(true);
                    written += Piece;
                }
            }

            return new Disk(path, free, written > 0 ? written / 1e6 / clock.Elapsed.TotalSeconds : 0, memory, true);
        }
        catch (UnauthorizedAccessException)
        {
            return new Disk(path, free, 0, memory, false);
        }
        catch (IOException)
        {
            return new Disk(path, free, 0, memory, true);
        }
    }
}
