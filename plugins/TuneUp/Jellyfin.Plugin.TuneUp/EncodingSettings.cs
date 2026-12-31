using System;
using System.Collections.Generic;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Plugin.TuneUp;

/// <summary>Jellyfin's playback settings as plain words, only the ones Tune Up may touch.</summary>
public static class EncodingSettings
{
    private static readonly string[] Names =
    [
        "HardwareAccelerationType", "VaapiDevice", "QsvDevice", "PreferSystemNativeHwDecoder", "HardwareDecodingCodecs", "EnableDecodingColorDepth10Hevc", "EnableDecodingColorDepth10Vp9",
        "EnableHardwareEncoding", "EnableIntelLowPowerH264HwEncoder", "EnableIntelLowPowerHevcHwEncoder", "EnableTonemapping", "EnableVppTonemapping", "AllowHevcEncoding", "AllowAv1Encoding", "EncoderPreset",
        "EnableThrottling", "EnableSegmentDeletion"
    ];

    /// <summary>Reads them.</summary>
    /// <param name="options">Jellyfin's settings.</param>
    /// <returns>Name and value.</returns>
    public static Dictionary<string, string> Read(EncodingOptions options)
    {
        var all = new Dictionary<string, string>();
        foreach (var name in Names)
        {
            all[name] = typeof(EncodingOptions).GetProperty(name)?.GetValue(options) switch
            {
                null => string.Empty,
                string[] list => string.Join(',', list),
                bool yes => yes ? "true" : "false",
                var other => other.ToString() ?? string.Empty
            };
        }

        return all;
    }

    /// <summary>Writes one.</summary>
    /// <param name="options">Jellyfin's settings.</param>
    /// <param name="name">Its name.</param>
    /// <param name="value">The new value.</param>
    public static void Write(EncodingOptions options, string name, string value)
    {
        if (Array.IndexOf(Names, name) < 0 || typeof(EncodingOptions).GetProperty(name) is not { } property)
        {
            return;
        }

        var type = property.PropertyType;
        object converted = type == typeof(bool) ? value == "true"
            : type == typeof(string[]) ? value.Split(',', StringSplitOptions.RemoveEmptyEntries)
            : type.IsEnum ? Enum.Parse(type, value, true)
            : value;
        property.SetValue(options, converted);
    }
}
