using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SubtitleCat.Configuration;

public sealed class PluginConfiguration : BasePluginConfiguration
{
    public string PreferredLanguage { get; set; } = "zh-CN";

    public int MaxResults { get; set; } = 20;

    public string BaseUrl { get; set; } = "https://www.subtitlecat.com";

    public int MaxSubtitleBytes { get; set; } = 10 * 1024 * 1024;
}
