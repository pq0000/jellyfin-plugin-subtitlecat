using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SubtitleCat.Configuration;

public sealed class PluginConfiguration : BasePluginConfiguration
{
    public string PreferredLanguage { get; set; } = "zh-CN";

    public int MaxResults { get; set; } = 20;

    public string BaseUrl { get; set; } = "https://www.subtitlecat.com";

    public int MaxSubtitleBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Auto uses Jellyfin metadata name first and falls back to the file name.
    /// Explicit values are MetadataName, FileName, SeriesName and CustomTemplate.
    /// </summary>
    public string TitleSource { get; set; } = "Auto";

    /// <summary>
    /// Template used when TitleSource is CustomTemplate. Supported placeholders:
    /// {Name}, {Title}, {FileName}, {MediaPath}, {SeriesName}, {Year},
    /// {ProductionYear}, {Season}, {Episode}, {SeasonEpisode}, {Language}.
    /// </summary>
    public string CustomQueryTemplate { get; set; } = "{Title}";

    public bool EnableFuzzyTitleSearch { get; set; } = true;

    public double MinimumTitleRelevance { get; set; } = 0.35;

    public bool AppendYearAndEpisode { get; set; } = true;

    public bool EnableCompactTitleAlias { get; set; } = true;

    public bool RemoveYearNoiseFromQuery { get; set; } = true;

    public bool EnableDiagnosticLogging { get; set; } = true;
}
