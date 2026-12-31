using System.Collections.Generic;

namespace Jellyfin.Plugin.TuneUp.Core;

/// <summary>A way of converting video: the name Jellyfin gives it and the ffmpeg arguments Jellyfin 12 uses for it (EncodingHelper.cs).</summary>
public sealed class Way
{
    private Way(string method, string node, string vendor)
    {
        Method = method;
        Node = node;
        Vendor = vendor;
    }

    /// <summary>Gets qsv, vaapi or nvenc.</summary>
    public string Method { get; }

    /// <summary>Gets the device, or nothing.</summary>
    public string Node { get; }

    /// <summary>Gets who made the chip.</summary>
    public string Vendor { get; }

    /// <summary>Gets the arguments that open the device.</summary>
    public string[] Open => Method switch
    {
        "qsv" => ["-init_hw_device", $"vaapi=va:{Node},driver=iHD", "-init_hw_device", "qsv=qs@va", "-filter_hw_device", "qs"],
        "vaapi" => ["-init_hw_device", $"vaapi=va:{Node}", "-filter_hw_device", "va"],
        _ => ["-init_hw_device", "cuda=cu:0", "-filter_hw_device", "cu"]
    };

    /// <summary>Gets the arguments that decode in the chip, and leave the picture there: if the chip can't, the next step fails instead of quietly using the processor.</summary>
    public string[] Decode => Method == "nvenc"
        ? ["-hwaccel", "cuda", "-hwaccel_output_format", "cuda", "-threads", "1"]
        : ["-hwaccel", "vaapi", "-hwaccel_output_format", "vaapi"];

    /// <summary>Gets the filter that brings a picture from memory into the chip.</summary>
    public string Upload => Method switch
    {
        "qsv" => "format=nv12,hwupload=extra_hw_frames=64,format=qsv",
        "vaapi" => "format=nv12,hwupload,format=vaapi",
        _ => "format=nv12,hwupload"
    };

    /// <summary>What is worth trying on this computer.</summary>
    /// <param name="machine">The computer.</param>
    /// <returns>The ways, the preferred one first.</returns>
    public static IReadOnlyList<Way> For(Machine machine)
    {
        var ways = new List<Way>();
        foreach (var gpu in machine.Gpus)
        {
            if (!gpu.CanOpen || gpu.Vendor == "nvidia")
            {
                continue;
            }

            if (gpu.Vendor == "intel")
            {
                ways.Add(new Way("qsv", gpu.Node, gpu.Vendor));
            }

            ways.Add(new Way("vaapi", gpu.Node, gpu.Vendor));
        }

        if (machine.Nvidia)
        {
            ways.Add(new Way("nvenc", string.Empty, "nvidia"));
        }

        return ways;
    }

    /// <summary>The filter that shrinks to 1080p inside the chip and hands the picture to the encoder.</summary>
    /// <param name="tonemap">none, opencl, vpp or cuda.</param>
    /// <returns>The filter.</returns>
    public string Shrink(string tonemap = "none")
    {
        if (Method == "nvenc")
        {
            return tonemap == "none"
                ? "scale_cuda=w=1920:h=1080:format=nv12"
                : "scale_cuda=w=1920:h=1080:format=p010,tonemap_cuda=format=nv12:p=bt709:t=bt709:m=bt709:tonemap=bt2390:peak=100:desat=0";
        }

        var hand = Method == "qsv" ? ",hwmap=derive_device=qsv,format=qsv" : string.Empty;
        return tonemap switch
        {
            "opencl" => "scale_vaapi=w=1920:h=1080:format=p010,hwmap=derive_device=opencl:mode=read,tonemap_opencl=format=nv12:p=bt709:t=bt709:m=bt709:tonemap=bt2390:peak=100:desat=0,"
                + (Method == "qsv" ? "hwmap=derive_device=qsv:mode=write:reverse=1:extra_hw_frames=16,format=qsv" : "hwmap=derive_device=vaapi:mode=write:reverse=1,format=vaapi"),
            "vpp" => "tonemap_vaapi=format=nv12:p=bt709:t=bt709:m=bt709:extra_hw_frames=32,scale_vaapi=w=1920:h=1080:format=nv12" + hand,
            _ => "scale_vaapi=w=1920:h=1080:format=nv12:extra_hw_frames=24" + hand
        };
    }
}
