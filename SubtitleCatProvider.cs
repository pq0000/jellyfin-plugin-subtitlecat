using Jellyfin.Plugin.SubtitleCat.Configuration;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;
using Jellyfin.Plugin.SubtitleCat.Models;
using Jellyfin.Plugin.SubtitleCat.Parsing;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.SubtitleCat;

public sealed class SubtitleCatProvider : ISubtitleProvider
{
    private readonly SubtitleCatHttpClient http;
    private readonly SubtitleCatParser parser;
    private readonly SubtitleCatDownloader downloader;
    private readonly PluginConfiguration configuration;

    public SubtitleCatProvider()
    {
        configuration = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        // Transport security must not depend on unverified host named-client registration.
        // Host provider discovery itself remains a separate, unverified integration gate.
        http = new SubtitleCatHttpClient(SubtitleCatUriPolicy.ParseOrigin(configuration.BaseUrl));
        parser = new SubtitleCatParser();
        downloader = new SubtitleCatDownloader(http, parser, new SrtValidator(), configuration);
    }

    public string Name => "SubtitleCat";

    public IEnumerable<VideoContentType> SupportedMediaTypes => new[] { VideoContentType.Movie, VideoContentType.Episode };

    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Array.Empty<RemoteSubtitleInfo>();
        }

        var query = BuildQuery(request);
        var baseUri = NormalizeBaseUri(configuration.BaseUrl);
        var searchUri = new Uri(baseUri, $"?search={Uri.EscapeDataString(query)}&show=1000");
        var html = await http.GetStringAsync(searchUri, cancellationToken).ConfigureAwait(false);
        var results = parser.ParseSearch(html, baseUri, string.IsNullOrWhiteSpace(request.Language) ? configuration.PreferredLanguage : request.Language);
        return results.Take(Math.Clamp(configuration.MaxResults, 1, 100)).Select(MapResult).ToArray();
    }

    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        var subtitleId = SubtitleCatSubtitleId.Decode(id);
        var stream = await downloader.DownloadAsync(id, cancellationToken).ConfigureAwait(false);
        return new SubtitleResponse
        {
            Language = SubtitleCatLanguage.Normalize(subtitleId.Language).ThreeLetterCode,
            Format = "srt",
            Stream = stream,
        };
    }

    private static Uri NormalizeBaseUri(string baseUrl)
    {
        return SubtitleCatUriPolicy.ParseOrigin(baseUrl);
    }

    private static string BuildQuery(SubtitleSearchRequest request)
    {
        var query = request.Name.Trim();
        if (request.ProductionYear is > 0) query += $" {request.ProductionYear}";
        if (request.ParentIndexNumber is >= 0 && request.IndexNumber is >= 0)
        {
            query += $" S{request.ParentIndexNumber:00}E{request.IndexNumber:00}";
        }

        return query;
    }

    private static RemoteSubtitleInfo MapResult(SubtitleCatSearchResult result)
    {
        var language = SubtitleCatLanguage.Normalize(result.Language);
        var id = new SubtitleCatSubtitleId(result.DetailUrl, result.Language, false).Encode();
        return new RemoteSubtitleInfo
        {
            Id = id,
            Name = result.Name,
            ThreeLetterISOLanguageName = language.ThreeLetterCode,
            ProviderName = "SubtitleCat",
            Format = "srt",
            IsHashMatch = false,
            CommunityRating = (float)result.Score,
        };
    }
}
