using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TuneUp.Configuration;

/// <summary>Settings.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the language of the page: auto, it or en.</summary>
    public string Language { get; set; } = "auto";

    /// <summary>Gets or sets a value indicating whether to count why films are converted.</summary>
    public bool CountReasons { get; set; } = true;
}
