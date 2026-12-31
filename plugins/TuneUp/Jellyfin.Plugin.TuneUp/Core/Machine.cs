using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>A video chip Linux shows under /dev/dri.</summary>
/// <param name="Node">Its device, such as /dev/dri/renderD128.</param>
/// <param name="Vendor">intel, amd, nvidia or other.</param>
/// <param name="CanOpen">Whether Jellyfin's own user may use it.</param>
public sealed record Gpu(string Node, string Vendor, bool CanOpen);

/// <summary>What the computer looks like from where Jellyfin runs. It only tells what is worth trying: what works is decided by the tests.</summary>
public sealed record Machine
{
    /// <summary>Gets linux, windows, mac or other.</summary>
    public string System { get; init; } = "other";

    /// <summary>Gets the processor's name.</summary>
    public string Cpu { get; init; } = string.Empty;

    /// <summary>Gets how many threads Jellyfin can use.</summary>
    public int Threads { get; init; } = 1;

    /// <summary>Gets the memory in MB.</summary>
    public long MemoryMb { get; init; }

    /// <summary>Gets a value indicating whether Jellyfin runs in a container.</summary>
    public bool Container { get; init; }

    /// <summary>Gets a value indicating whether an NVIDIA driver is there.</summary>
    public bool Nvidia { get; init; }

    /// <summary>Gets the video chips.</summary>
    public IReadOnlyList<Gpu> Gpus { get; init; } = Array.Empty<Gpu>();

    /// <summary>Looks at this computer.</summary>
    /// <returns>What it found.</returns>
    public static Machine Read()
    {
        var linux = OperatingSystem.IsLinux();
        return new Machine
        {
            System = linux ? "linux" : OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "mac" : "other",
            Cpu = linux ? CpuName() : RuntimeInformation.ProcessArchitecture.ToString(),
            Threads = Environment.ProcessorCount,
            MemoryMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024,
            Container = linux && (File.Exists("/.dockerenv") || File.Exists("/run/.containerenv")),
            Nvidia = OperatingSystem.IsWindows() || (linux && (File.Exists("/dev/nvidia0") || File.Exists("/dev/nvidiactl"))),
            Gpus = linux ? RenderNodes() : Array.Empty<Gpu>()
        };
    }

    private static string CpuName()
    {
        try
        {
            var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
            return line is null ? RuntimeInformation.ProcessArchitecture.ToString() : line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static List<Gpu> RenderNodes()
    {
        var found = new List<Gpu>();
        if (!Directory.Exists("/dev/dri"))
        {
            return found;
        }

        foreach (var node in Directory.EnumerateFileSystemEntries("/dev/dri", "renderD*").Order(StringComparer.Ordinal))
        {
            var vendor = "other";
            try
            {
                vendor = File.ReadAllText($"/sys/class/drm/{Path.GetFileName(node)}/device/vendor").Trim().ToLower(CultureInfo.InvariantCulture) switch
                {
                    "0x8086" => "intel",
                    "0x1002" => "amd",
                    "0x10de" => "nvidia",
                    _ => "other"
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not every kernel or container says it: the tests will.
            }

            found.Add(new Gpu(node, vendor, CanOpen(node)));
        }

        return found;
    }

    private static bool CanOpen(string node)
    {
        try
        {
            using var file = new FileStream(node, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            // Opened, but not a normal file: the permission is there.
            return true;
        }
    }
}
