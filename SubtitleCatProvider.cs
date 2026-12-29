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
        http = new SubtitleCatHttpClient(SubtitleCatUriPolicy.ParseOrigin(configuration.BaseUrl));
        parser = new SubtitleCatParser();
        downloader = new SubtitleCatDownloader(http, parser, new SrtValidator(), configuration);
    }

    internal SubtitleCatProvider(
        SubtitleCatHttpClient http,
        SubtitleCatParser parser,
        SubtitleCatDownloader downloader,
        PluginConfiguration configuration)
    {
        this.http = http;
        this.parser = parser;
        this.downloader = downloader;
        this.configuration = configuration;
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
        var requestedLanguage = string.IsNullOrWhiteSpace(request.Language)
            ? configuration.PreferredLanguage
            : request.Language;
        var searchUri = new Uri(baseUri, $"?search={Uri.EscapeDataString(query)}&show=1000");
        var html = await http.GetStringAsync(searchUri, cancellationToken).ConfigureAwait(false);
        var rows = ParseSearchSafely(html, baseUri);
        var topRows = rows
            .OrderByDescending(item => item.Score)
            .Take(Math.Clamp(configuration.MaxResults, 1, 100));

        var results = new List<SubtitleCatSearchResult>();
        foreach (var row in topRows)
        {
            if (SubtitleCatLanguage.IsChinese(requestedLanguage))
            {
                results.AddRange(await ExpandChineseDetailAsync(row, requestedLanguage, cancellationToken)
                    .ConfigureAwait(false));
            }
            else if (SubtitleCatLanguage.Matches(requestedLanguage, row.Language))
            {
                results.Add(row);
            }
            else
            {
                results.AddRange(await ExpandDetailMatchesAsync(row, requestedLanguage, cancellationToken)
                    .ConfigureAwait(false));
            }
        }

        return results
            .DistinctBy(item => $"{item.DetailUrl}|{SubtitleCatLanguage.Normalize(item.Language).SiteCode}|{item.IsConverted}",
                StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => VariantPreference(item, requestedLanguage))
            .ThenByDescending(item => item.Score)
            .Take(Math.Clamp(configuration.MaxResults, 1, 100))
            .Select(MapResult)
            .ToArray();
    }

    public async Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        var subtitleId = SubtitleCatSubtitleId.Decode(id);
        var stream = await downloader.DownloadAsync(id, cancellationToken).ConfigureAwait(false);
        var language = subtitleId.ConvertTraditionalToSimplified
            ? "zho"
            : SubtitleCatLanguage.Normalize(subtitleId.Language).ThreeLetterCode;

        return new SubtitleResponse
        {
            Language = language,
            Format = "srt",
            Stream = stream,
        };
    }

    private static Uri NormalizeBaseUri(string baseUrl) =>
        SubtitleCatUriPolicy.ParseOrigin(baseUrl);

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

    private async Task<IReadOnlyList<SubtitleCatSearchResult>> ExpandChineseDetailAsync(
        SubtitleCatSearchResult row,
        string requestedLanguage,
        CancellationToken cancellationToken)
    {
        SubtitleCatDetail? detail;
        try
        {
            detail = await FetchDetailAsync(row.DetailUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or FormatException or UriFormatException)
        {
            // The search row itself can still be downloadable if its language
            // was inferred correctly. Detail expansion is an enhancement.
            return SubtitleCatLanguage.IsChinese(row.Language)
                ? new[] { row with { IsConverted = false } }
                : Array.Empty<SubtitleCatSearchResult>();
        }

        var translations = detail.Downloads
            .Where(link => !link.IsOriginal)
            .ToList();

        var simplified = translations
            .Where(link => SubtitleCatLanguage.Matches("zh-CN", link.Language))
            .GroupBy(link => SubtitleCatLanguage.Normalize(link.Language).SiteCode, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        var traditional = translations
            .Where(link => SubtitleCatLanguage.Matches("zh-TW", link.Language))
            .GroupBy(link => SubtitleCatLanguage.Normalize(link.Language).SiteCode, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();

        var candidates = new List<SubtitleCatSearchResult>();

        foreach (var link in simplified)
        {
            candidates.Add(CreateVariant(row, "chi", false));
        }

        foreach (var link in traditional)
        {
            // Keep the original traditional candidate even when a simplified
            // sibling exists; users can choose either script.
            candidates.Add(CreateVariant(row, "zht", false));

            // The derived simplified candidate is a fallback for pages that
            // only expose traditional Chinese. When an original simplified
            // subtitle exists, the converted copy would be redundant.
            if (SubtitleCatLanguage.ShouldConvertTraditionalToSimplified(requestedLanguage) &&
                simplified.Count == 0)
            {
                candidates.Add(CreateVariant(row, "zht", true));
            }
        }

        return candidates;
    }

    private async Task<IReadOnlyList<SubtitleCatSearchResult>> ExpandDetailMatchesAsync(
        SubtitleCatSearchResult row,
        string requestedLanguage,
        CancellationToken cancellationToken)
    {
        try
        {
            var detail = await FetchDetailAsync(row.DetailUrl, cancellationToken).ConfigureAwait(false);
            return detail.Downloads
                .Where(link => !link.IsOriginal && SubtitleCatLanguage.Matches(requestedLanguage, link.Language))
                .GroupBy(link => SubtitleCatLanguage.Normalize(link.Language).SiteCode, StringComparer.OrdinalIgnoreCase)
                .Select(group => CreateVariant(row, group.Key, false))
                .ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            return Array.Empty<SubtitleCatSearchResult>();
        }
        catch (InvalidDataException)
        {
            return Array.Empty<SubtitleCatSearchResult>();
        }
        catch (FormatException)
        {
            return Array.Empty<SubtitleCatSearchResult>();
        }
    }

    private async Task<SubtitleCatDetail> FetchDetailAsync(string detailUrl, CancellationToken cancellationToken)
    {
        var detailUri = new Uri(detailUrl);
        var detailHtml = await http.GetStringAsync(detailUri, cancellationToken).ConfigureAwait(false);
        return ParseDetailSafely(detailHtml, detailUri);
    }

    // A malformed or unexpected detail/search page must never crash the Jellyfin
    // subtitle provider. Parsing failures degrade to an empty result set instead
    // of an unhandled exception that would fail the host subtitle request.
    private IReadOnlyList<SubtitleCatSearchResult> ParseSearchSafely(string html, Uri baseUri)
    {
        try
        {
            return parser.ParseSearch(html, baseUri, null);
        }
        catch (ArgumentException)
        {
            return Array.Empty<SubtitleCatSearchResult>();
        }
        catch (InvalidDataException)
        {
            return Array.Empty<SubtitleCatSearchResult>();
        }
        catch (UriFormatException)
        {
            return Array.Empty<SubtitleCatSearchResult>();
        }
    }

    private SubtitleCatDetail ParseDetailSafely(string html, Uri detailUri)
    {
        try
        {
            return parser.ParseDetail(html, detailUri);
        }
        catch (ArgumentException)
        {
            return new SubtitleCatDetail(detailUri.ToString(), detailUri.AbsolutePath, Array.Empty<SubtitleCatDownloadLink>());
        }
        catch (InvalidDataException)
        {
            return new SubtitleCatDetail(detailUri.ToString(), detailUri.AbsolutePath, Array.Empty<SubtitleCatDownloadLink>());
        }
        catch (UriFormatException)
        {
            return new SubtitleCatDetail(detailUri.ToString(), detailUri.AbsolutePath, Array.Empty<SubtitleCatDownloadLink>());
        }
    }

    private static SubtitleCatSearchResult CreateVariant(
        SubtitleCatSearchResult row,
        string language,
        bool isConverted) =>
        new(
            row.DetailUrl,
            row.Name,
            language,
            SubtitleCatLanguage.Normalize(language).ThreeLetterCode,
            row.SeasonEpisode,
            row.Score,
            row.Downloads,
            row.Rating,
            isConverted);

    private static int VariantPreference(SubtitleCatSearchResult result, string requestedLanguage)
    {
        var siteCode = SubtitleCatLanguage.Normalize(result.Language).SiteCode;
        if (SubtitleCatLanguage.IsTraditionalScript(requestedLanguage))
        {
            if (siteCode == "zht") return 0;
            if (siteCode == "chi") return 1;
            return 3;
        }

        if (result.IsConverted) return 1;
        if (siteCode == "chi") return 0;
        if (siteCode == "zht") return 2;
        return 3;
    }

    private static RemoteSubtitleInfo MapResult(SubtitleCatSearchResult result)
    {
        var language = SubtitleCatLanguage.Normalize(result.Language);
        var id = new SubtitleCatSubtitleId(
            result.DetailUrl,
            result.Language,
            false,
            result.IsConverted).Encode();

        var displayName = result.Name;
        if (language.SiteCode is "chi" or "zht")
        {
            var variant = result.IsConverted
                ? "繁體轉簡體"
                : language.SiteCode == "chi"
                    ? "簡體中文"
                    : "繁體中文";
            displayName = $"{result.Name} [{variant}]";
        }

        return new RemoteSubtitleInfo
        {
            Id = id,
            Name = displayName,
            ThreeLetterISOLanguageName = language.ThreeLetterCode,
            ProviderName = "SubtitleCat",
            Format = "srt",
            IsHashMatch = false,
            CommunityRating = (float)result.Score,
        };
    }
}
