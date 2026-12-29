using System.Net;
using Jellyfin.Plugin.SubtitleCat.Configuration;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;
using Jellyfin.Plugin.SubtitleCat.Parsing;
using Jellyfin.Plugin.SubtitleCat.Search;
using MediaBrowser.Controller.Subtitles;
using Xunit;

namespace Jellyfin.Plugin.SubtitleCat.Tests;

public sealed class NoiseFileNameTitleTests
{
    [Fact]
    public void CatalogCodeIsExtractedFromNoisyFileName()
    {
        var request = new SubtitleSearchRequest
        {
            Name = "nsfs524 long metadata title 2026",
            MediaPath = "/media/489155.com@NSFS-524-C.mp4",
            Language = "zho"
        };

        var resolution = TitleQueryBuilder.Resolve(request, new PluginConfiguration());

        Assert.Equal("CatalogCode", resolution.SelectedSource);
        Assert.Equal("NSFS-524", resolution.QueryVariants[0]);
    }

    [Fact]
    public void SitePrefixLanguageMarkerAndReleaseNoiseAreNormalized()
    {
        var request = new SubtitleSearchRequest
        {
            Name = "tg999.com-super man-ch",
            ProductionYear = 2025,
            Language = "zh-CN"
        };

        var resolution = TitleQueryBuilder.Resolve(request, new PluginConfiguration());

        Assert.Equal(TitleQueryBuilder.MetadataNameSource, resolution.SelectedSource);
        Assert.Equal("superman", resolution.CompactTitle);
        Assert.Contains("Super Man", resolution.CleanedTitle, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("superman", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2025", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tg999", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("com", resolution.TitleTokens, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("ch", resolution.TitleTokens, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            resolution.QueryVariants,
            query => query.Contains("super man superman", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("superman 2025", resolution.QueryVariants[0]);
        Assert.Equal("super man 2025", resolution.QueryVariants[1]);
        Assert.Equal("superman", resolution.QueryVariants[2]);
        Assert.Equal("super man", resolution.QueryVariants[3]);

        var canonicalCandidate = TitleQueryBuilder.MatchScore(
            resolution,
            "Superman (2025) 1080p BluRay WEB-DL x264 HDR",
            request);
        var noisyFileNameCandidate = TitleQueryBuilder.MatchScore(
            resolution,
            "tg999.com-super man-ch",
            request);
        var unrelatedCandidate = TitleQueryBuilder.MatchScore(
            resolution,
            "Batman (2025) 1080p",
            request);

        Assert.True(canonicalCandidate >= 0.9d, $"canonical score was {canonicalCandidate}");
        Assert.True(noisyFileNameCandidate >= 0.9d, $"noisy score was {noisyFileNameCandidate}");
        Assert.True(unrelatedCandidate < 0.35d, $"unrelated score was {unrelatedCandidate}");
    }

    [Fact]
    public void DisablingCompactAliasRemovesCompactQueryVariants()
    {
        var request = new SubtitleSearchRequest
        {
            Name = "tg999.com-super man-ch",
            ProductionYear = 2025,
            Language = "zh-CN"
        };
        var config = new PluginConfiguration { EnableCompactTitleAlias = false };

        var resolution = TitleQueryBuilder.Resolve(request, config);

        Assert.Equal(
            new[] { "super man 2025", "super man" },
            resolution.QueryVariants);
        Assert.DoesNotContain(
            resolution.QueryVariants,
            query => query.Contains("superman", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void InvalidMetadataTitleFallsBackToFileName()
    {
        var request = new SubtitleSearchRequest
        {
            Name = "tg999.com-ch",
            MediaPath = "/movies/tg999.com-super man-ch.mp4",
            ProductionYear = 2025
        };

        var resolution = TitleQueryBuilder.Resolve(request, new PluginConfiguration());

        Assert.Equal(TitleQueryBuilder.FileNameSource, resolution.SelectedSource);
        Assert.True(resolution.UsedFallback);
        Assert.Equal("superman", resolution.CompactTitle);
        Assert.Contains("Super Man", resolution.CleanedTitle, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tg999", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FileNameSourceRemovesTechnicalNoiseAndExtractsYear()
    {
        var request = new SubtitleSearchRequest
        {
            Name = "ignored metadata title",
            MediaPath = "/movies/Super.Man.2025.1080p.BluRay.x264-WEB-DL.mp4"
        };
        var config = new PluginConfiguration { TitleSource = TitleQueryBuilder.FileNameSource };

        var resolution = TitleQueryBuilder.Resolve(request, config);

        Assert.Equal(TitleQueryBuilder.FileNameSource, resolution.SelectedSource);
        Assert.Equal("superman", resolution.CompactTitle);
        Assert.Contains("2025", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1080p", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bluray", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("x264", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CustomTemplateCanUseFileNameAndEpisode()
    {
        var request = new SubtitleSearchRequest
        {
            Name = "Episode Title",
            MediaPath = "/tv/Super.Man.S01E02.1080p.mp4",
            ParentIndexNumber = 1,
            IndexNumber = 2
        };
        var config = new PluginConfiguration
        {
            TitleSource = TitleQueryBuilder.CustomTemplateSource,
            CustomQueryTemplate = "{FileName} {SeasonEpisode}"
        };

        var resolution = TitleQueryBuilder.Resolve(request, config);

        Assert.Equal(TitleQueryBuilder.CustomTemplateSource, resolution.SelectedSource);
        Assert.Contains("Super Man", resolution.CleanedTitle, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("S01E02", resolution.SearchQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InternalChInWordIsNotTreatedAsLanguageMarker()
    {
        var resolution = TitleQueryBuilder.Resolve(
            new SubtitleSearchRequest { Name = "CHicago" },
            new PluginConfiguration());

        Assert.Equal("chicago", resolution.CompactTitle);
        Assert.Contains("CHicago", resolution.CleanedTitle, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProviderSendsNormalizedFileNameQueryAndKeepsChineseRow()
    {
        var origin = new Uri("https://www.subtitlecat.com/");
        var handler = new RecordingHandler();
        using var limiter = new RequestRateLimiter(TimeSpan.Zero);
        var http = new SubtitleCatHttpClient(handler, origin, limiter);
        var parser = new SubtitleCatParser();
        var config = new PluginConfiguration();
        var downloader = new SubtitleCatDownloader(http, parser, new SrtValidator(), config);
        var provider = new SubtitleCatProvider(http, parser, downloader, config);

        var results = await provider.Search(
            new SubtitleSearchRequest
            {
                Name = "tg999.com-super man-ch",
                Language = "zh-CN"
            },
            CancellationToken.None);

        var searchUrls = handler.Urls
            .Where(url => url.Contains("search=", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(
            new[]
            {
                "?search=superman&show=1000",
                "?search=super%20man&show=1000"
            },
            searchUrls);
        Assert.All(
            searchUrls,
            url =>
            {
                Assert.DoesNotContain("tg999", url, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("-ch", url, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(
                    "super%20man%20superman",
                    url,
                    StringComparison.OrdinalIgnoreCase);
            });
        Assert.NotEmpty(results);
    }

    [Fact]
    public async Task ProviderFallsBackFromCompactQueryToSpacedTitleQuery()
    {
        var origin = new Uri("https://www.subtitlecat.com/");
        var handler = new RecordingHandler("Superman 中文 1080p")
        {
            SearchResponseFactory = query =>
                query.Contains("search=superman", StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : "<a href='/subs/129/superman.html'>Superman 中文 1080p</a>"
        };
        using var limiter = new RequestRateLimiter(TimeSpan.Zero);
        var http = new SubtitleCatHttpClient(handler, origin, limiter);
        var parser = new SubtitleCatParser();
        var config = new PluginConfiguration();
        var downloader = new SubtitleCatDownloader(http, parser, new SrtValidator(), config);
        var provider = new SubtitleCatProvider(http, parser, downloader, config);

        var results = await provider.Search(
            new SubtitleSearchRequest
            {
                Name = "tg999.com-super man-ch",
                Language = "zh-CN"
            },
            CancellationToken.None);

        Assert.Equal("?search=superman&show=1000", handler.Urls[0]);
        Assert.Equal("?search=super%20man&show=1000", handler.Urls[1]);
        Assert.NotEmpty(results);
    }

    [Fact]
    public async Task ChineseOnlyCandidateIsNotFilteredByEnglishQueryRelevance()
    {
        var origin = new Uri("https://www.subtitlecat.com/");
        var handler = new RecordingHandler("超人 中文字幕 1080p");
        using var limiter = new RequestRateLimiter(TimeSpan.Zero);
        var http = new SubtitleCatHttpClient(handler, origin, limiter);
        var parser = new SubtitleCatParser();
        var config = new PluginConfiguration { MinimumTitleRelevance = 0.35 };
        var downloader = new SubtitleCatDownloader(http, parser, new SrtValidator(), config);
        var provider = new SubtitleCatProvider(http, parser, downloader, config);

        var results = await provider.Search(
            new SubtitleSearchRequest
            {
                Name = "tg999.com-super man-ch",
                Language = "zh-CN"
            },
            CancellationToken.None);

        Assert.NotEmpty(results);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string searchText;

        public RecordingHandler(string searchText = "Superman 中文 1080p")
        {
            this.searchText = searchText;
        }

        public List<string> Urls { get; } = new();

        public Func<string, string>? SearchResponseFactory { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.Query;
            Urls.Add(url);

            if (url.Contains("search=", StringComparison.Ordinal))
            {
                var responseHtml = SearchResponseFactory?.Invoke(url) ??
                    $"<a href='/subs/129/superman.html'>{searchText}</a>";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        responseHtml,
                        System.Text.Encoding.UTF8,
                        "text/html")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent("not found")
            });
        }
    }
}
