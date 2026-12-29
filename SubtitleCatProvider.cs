using System.Diagnostics;
using Jellyfin.Plugin.SubtitleCat.Configuration;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;
using Jellyfin.Plugin.SubtitleCat.Models;
using Jellyfin.Plugin.SubtitleCat.Parsing;
using Jellyfin.Plugin.SubtitleCat.Search;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleCat;

public sealed class SubtitleCatProvider : ISubtitleProvider
{
    private readonly SubtitleCatHttpClient http;
    private readonly SubtitleCatParser parser;
    private readonly SubtitleCatDownloader downloader;
    private readonly PluginConfiguration configuration;
    private readonly ILogger<SubtitleCatProvider>? logger;

    private const int MinimumQueryCandidateCount = 3;

    public SubtitleCatProvider(ILogger<SubtitleCatProvider>? logger = null)
    {
        this.logger = logger;
        configuration = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        http = new SubtitleCatHttpClient(SubtitleCatUriPolicy.ParseOrigin(configuration.BaseUrl));
        parser = new SubtitleCatParser();
        downloader = new SubtitleCatDownloader(http, parser, new SrtValidator(), configuration);
    }

    internal SubtitleCatProvider(
        SubtitleCatHttpClient http,
        SubtitleCatParser parser,
        SubtitleCatDownloader downloader,
        PluginConfiguration configuration,
        ILogger<SubtitleCatProvider>? logger = null)
    {
        this.http = http;
        this.parser = parser;
        this.downloader = downloader;
        this.configuration = configuration;
        this.logger = logger;
    }

    public string Name => "SubtitleCat";

    public IEnumerable<VideoContentType> SupportedMediaTypes => new[] { VideoContentType.Movie, VideoContentType.Episode };

    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();
        var resolution = TitleQueryBuilder.Resolve(request, configuration);
        if (string.IsNullOrWhiteSpace(resolution.SearchQuery))
        {
            LogInformation(
                "SubtitleCat search skipped because no usable title source was available: titleSource={TitleSource}",
                resolution.SelectedSource);
            return Array.Empty<RemoteSubtitleInfo>();
        }

        var baseUri = NormalizeBaseUri(configuration.BaseUrl);
        var requestedLanguage = string.IsNullOrWhiteSpace(request.Language)
            ? configuration.PreferredLanguage
            : request.Language;

        LogInformation(
            "SubtitleCat search started: titleSource={TitleSource}, usedFallback={UsedFallback}, fallbackReason={FallbackReason}, query={Query}, queryVariantCount={QueryVariantCount}, language={Language}, fuzzy={Fuzzy}",
            resolution.SelectedSource,
            resolution.UsedFallback,
            resolution.FallbackReason ?? "none",
            resolution.LogQuery,
            resolution.QueryVariants.Count,
            requestedLanguage,
            configuration.EnableFuzzyTitleSearch);

        var mergedRows = new Dictionary<string, SubtitleCatSearchResult>(StringComparer.OrdinalIgnoreCase);
        Exception? lastSearchException = null;
        int? selectedVariantIndex = null;
        string? selectedQuery = null;

        for (var variantIndex = 0; variantIndex < resolution.QueryVariants.Count; variantIndex++)
        {
            var query = resolution.QueryVariants[variantIndex];
            var searchUri = new Uri(baseUri, $"?search={Uri.EscapeDataString(query)}&show=1000");

            try
            {
                LogInformation(
                    "SubtitleCat search query attempt started: variantIndex={VariantIndex}, query={Query}",
                    variantIndex,
                    query);

                var html = await http.GetStringAsync(searchUri, cancellationToken).ConfigureAwait(false);
                var variantRows = ParseSearchSafely(html, baseUri);
                var addedCount = 0;

                foreach (var row in variantRows)
                {
                    if (!mergedRows.TryGetValue(row.DetailUrl, out var existing))
                    {
                        mergedRows[row.DetailUrl] = row;
                        addedCount++;
                    }
                    else if (row.Score > existing.Score)
                    {
                        mergedRows[row.DetailUrl] = row;
                    }
                }

                LogInformation(
                    "SubtitleCat search query attempt completed: variantIndex={VariantIndex}, query={Query}, candidateCount={CandidateCount}, addedCount={AddedCount}, mergedCandidateCount={MergedCandidateCount}",
                    variantIndex,
                    query,
                    variantRows.Count,
                    addedCount,
                    mergedRows.Count);

                if (variantRows.Count >= MinimumQueryCandidateCount)
                {
                    selectedVariantIndex = variantIndex;
                    selectedQuery = query;
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastSearchException = ex;
                LogWarning(
                    "SubtitleCat search query attempt failed: variantIndex={VariantIndex}, query={Query}, errorType={ErrorType}",
                    variantIndex,
                    query,
                    ex.GetType().Name);
            }
        }

        if (mergedRows.Count == 0 && lastSearchException is not null)
        {
            throw lastSearchException;
        }

        var rows = mergedRows.Values.ToArray();
        LogInformation(
            "SubtitleCat search variants completed: attemptedVariantCount={AttemptedVariantCount}, selectedVariantIndex={SelectedVariantIndex}, selectedQuery={SelectedQuery}, mergedCandidateCount={MergedCandidateCount}",
            resolution.QueryVariants.Count,
            selectedVariantIndex?.ToString() ?? "none",
            selectedQuery ?? "none",
            rows.Length);

        var maxResults = Math.Clamp(configuration.MaxResults, 1, 100);
        var minimumRelevance = Math.Clamp(configuration.MinimumTitleRelevance, 0d, 1d);
        var scoredRows = rows
            .Select(row =>
            {
                var comparable = TitleQueryBuilder.IsTitleComparable(resolution, row.Name);
                var relevance = TitleQueryBuilder.MatchScore(resolution, row.Name, request);
                return new { row, comparable, relevance };
            })
            .Where(item => !configuration.EnableFuzzyTitleSearch ||
                           !item.comparable ||
                           item.relevance >= minimumRelevance)
            .OrderByDescending(item => item.relevance)
            .ThenByDescending(item => item.row.Score)
            .Take(maxResults)
            .Select(item => item.row with { Relevance = item.relevance });

        var results = new List<SubtitleCatSearchResult>();
        var detailIndex = 0;
        foreach (var row in scoredRows)
        {
            detailIndex++;
            if (SubtitleCatLanguage.IsChinese(requestedLanguage))
            {
                results.AddRange(await ExpandChineseDetailAsync(row, requestedLanguage, cancellationToken)
                    .ConfigureAwait(false));
            }
            else if (SubtitleCatLanguage.Matches(requestedLanguage, row.Language))
            {
                results.Add(row);
                LogDebug("SubtitleCat search row selected directly: detailIndex={DetailIndex}, language={Language}",
                    detailIndex, row.Language);
            }
            else
            {
                results.AddRange(await ExpandDetailMatchesAsync(row, requestedLanguage, cancellationToken)
                    .ConfigureAwait(false));
            }
        }

        var finalResults = results
            .DistinctBy(item => $"{item.DetailUrl}|{SubtitleCatLanguage.Normalize(item.Language).SiteCode}|{item.IsConverted}",
                StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => VariantPreference(item, requestedLanguage))
            .ThenByDescending(item => item.Relevance)
            .ThenByDescending(item => item.Score)
            .Take(maxResults)
            .Select(MapResult)
            .ToArray();

        LogInformation(
            "SubtitleCat search completed: resultCount={ResultCount}, elapsedMs={ElapsedMs}",
            finalResults.Length,
            stopwatch.ElapsedMilliseconds);
        return finalResults;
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

    private void LogInformation(string message, params object[] args)
    {
        if (configuration.EnableDiagnosticLogging)
        {
            logger?.LogInformation(message, args);
        }
    }

    private void LogWarning(string message, params object[] args)
    {
        if (configuration.EnableDiagnosticLogging)
        {
            logger?.LogWarning(message, args);
        }
    }

    private void LogDebug(string message, params object[] args)
    {
        if (configuration.EnableDiagnosticLogging)
        {
            logger?.LogDebug(message, args);
        }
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
            LogWarning(
                "SubtitleCat Chinese detail expansion failed and degraded: language={Language}, fallback={Fallback}, errorType={ErrorType}",
                requestedLanguage,
                SubtitleCatLanguage.IsChinese(row.Language) ? "original_search_row" : "empty",
                ex.GetType().Name);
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

        if (candidates.Count == 0 && detail.Downloads.Any(link => link.IsOriginal))
        {
            // No Chinese variant generated on the site yet: offer on-demand
            // generation (the site's Translate button), done locally at
            // download time from the original SRT.
            candidates.Add(CreateVariant(row, "chi", false) with { GenerateTranslation = true });
        }

        LogDebug("SubtitleCat Chinese detail expansion selected: language={Language}, candidateCount={Count}",
            requestedLanguage, candidates.Count);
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
            var candidates = detail.Downloads
                .Where(link => !link.IsOriginal && SubtitleCatLanguage.Matches(requestedLanguage, link.Language))
                .GroupBy(link => SubtitleCatLanguage.Normalize(link.Language).SiteCode, StringComparer.OrdinalIgnoreCase)
                .Select(group => CreateVariant(row, group.Key, false))
                .ToArray();
            LogDebug("SubtitleCat detail expansion selected: language={Language}, candidateCount={Count}",
                requestedLanguage, candidates.Length);
            return candidates;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or FormatException)
        {
            LogWarning(
                "SubtitleCat detail expansion failed and was skipped: language={Language}, errorType={ErrorType}",
                requestedLanguage,
                ex.GetType().Name);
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
            result.IsConverted,
            result.GenerateTranslation).Encode();

        var displayName = result.Name;
        if (language.SiteCode is "chi" or "zht")
        {
            var variant = result.GenerateTranslation
                ? "點擊生成簡體"
                : result.IsConverted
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
