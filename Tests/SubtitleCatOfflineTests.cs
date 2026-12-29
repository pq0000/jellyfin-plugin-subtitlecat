using System.Net;
using System.Text;
using Jellyfin.Plugin.SubtitleCat.Configuration;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;
using Jellyfin.Plugin.SubtitleCat.Models;
using Jellyfin.Plugin.SubtitleCat.Parsing;
using MediaBrowser.Controller.Subtitles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Plugin.SubtitleCat.Tests;

// Directed cases, all using local strings or a fake HTTP handler.
public sealed class SubtitleCatOfflineTests
{
    private int count;

    [Fact]
    public async Task AllDirectedOfflineCasesPass()
    {
        var exitCode = await Main();
        Xunit.Assert.Equal(0, exitCode);
    }

    private async Task<int> Main()
    {
        var parser = new SubtitleCatParser();
        var origin = new Uri("https://www.subtitlecat.com/");
        var page = new Uri(origin, "subs/123/example-show.html");
        var rows = parser.ParseSearch(ReadFixture("search.html"), origin, "zh-CN");
        Assert(rows.Count == 1 && rows[0].Rating == 4.5 && rows[0].Downloads == 1200 &&
            rows[0].SeasonEpisode == "S01E01", "decimal rating, counts and episode survive search parsing"); // 1
        var realSearch = parser.ParseSearch(ReadFixture("search.real.html"), origin, null);
        Assert(realSearch.Count > 0, "real public search snapshot parses at least one detail result");
        var realDetail = parser.ParseDetail(ReadFixture("detail.real.html"), new Uri(origin, realSearch[0].DetailUrl));
        Assert(realDetail.Downloads.Count > 0, "real public detail snapshot parses at least one SRT link");
        var services = new ServiceCollection();
        services.AddSingleton<ISubtitleProvider, SubtitleCatProvider>();
        var container = services.BuildServiceProvider();
        var resolvedProvider = container.GetRequiredService<ISubtitleProvider>();
        Assert(resolvedProvider.Name == "SubtitleCat", "DI container resolves the registered subtitle provider");
        Assert(Parse("example-show-chi.srt").Single().Url == new Uri(page, "example-show-chi.srt").ToString(),
            "basename relative link"); // 2
        Assert(Parse("/subs/123/example-show-zh-cn.srt").Single().Language == "zh-cn", "root relative zh-cn"); // 3
        Assert(Parse("//www.subtitlecat.com/subs/123/example-show-zh-tw.srt").Single().Language == "zh-tw",
            "protocol relative zh-tw"); // 4
        Assert(Parse("https://www.subtitlecat.com/subs/123/example-show-zht.srt?download=1").Single().Language == "zht",
            "absolute link with query"); // 5
        var detail = parser.ParseDetail("<a href='example-show-orig.srt'>o</a>" +
            "<a href='example-show-orig.srt'>duplicate</a><a href='https://evil.invalid/a-eng.srt'>x</a>", page);
        Assert(detail.Downloads.Count == 1 && detail.Downloads[0].IsOriginal, "original, dedup and foreign link rejection"); // 6
        Assert(SubtitleCatLanguage.Matches("zh-TW", "zht") && !SubtitleCatLanguage.Matches("eng", "orig") &&
            !SubtitleCatLanguage.Matches("eng", "unknown"), "traditional alias and no silent English mapping"); // 7
        var validator = new SrtValidator();
        var valid = validator.Validate(Encoding.UTF8.GetBytes("\uFEFF" + ReadFixture("sample.srt")), "text/plain", 1024);
        var looseSrt = "1\r\n00:00:01,000 --> 00:00:02,000\r\n\r\n第一行\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\n第二行";
        var emptyTextSrt = "1\r\n00:00:01,000 --> 00:00:02,000\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\n第二行";
        Assert(valid.IsValid && valid.CueCount == 2 &&
            validator.Validate(new byte[] { 0xff }, "text/plain", 1024).Error == "INVALID_UTF8" &&
            !validator.Validate(Encoding.UTF8.GetBytes("<html>error</html>"), "text/html", 1024).IsValid &&
            validator.Validate(Encoding.UTF8.GetBytes(looseSrt), "text/plain", 1024) is { IsValid: true, CueCount: 2 } &&
            !validator.Validate(Encoding.UTF8.GetBytes(emptyTextSrt), "text/plain", 1024).IsValid,
            "BOM SRT accepted, internal blank line tolerated, invalid UTF8, HTML and empty cue rejected"); // 8
        var simplifiedSibling = parser.ParseSearch("<a href='/subs/123/movie.html'>Movie</a> (Chinese Simplified)", origin, "zh-CN");
        var traditionalSibling = parser.ParseSearch("<a href='/subs/124/movie.html'>Movie</a> (Chinese Traditional)", origin, "zh-TW");
        Assert(simplifiedSibling.Count == 1 && traditionalSibling.Count == 1,
            "language text outside anchor still matches simplified and traditional requests");
        var choices = parser.ParseDetail("<a href='example-show-eng.srt'>e</a><a href='example-show-chi.srt'>c</a>" +
            "<a href='example-show-orig.srt'>o</a>", page);
        Assert(SubtitleCatDownloadSelection.Select(choices, new(page.ToString(), "zh-CN", false)).Language == "chi",
            "translation selection is exact"); // 9
        Assert(ThrowsSync<InvalidDataException>(() => SubtitleCatDownloadSelection.Select(choices, new(page.ToString(), "zht", false))),
            "missing translation fails without language or original fallback"); // 10
        Assert(SubtitleCatDownloadSelection.Select(choices, new(page.ToString(), "chi", true)).IsOriginal,
            "explicit original selection independent of translation language"); // 11
        var forged = new SubtitleCatSubtitleId("https://evil.invalid/subs/123/show.html", "chi", false);
        Assert(SubtitleCatSubtitleId.Decode(forged.Encode()) == forged &&
            ThrowsSync<InvalidDataException>(() => SubtitleCatUriPolicy.RequireDetailTarget(origin,
                SubtitleCatSubtitleId.Decode(forged.Encode()).DetailUrl)), "forged ID rejected by origin gate"); // 12

        using var limiter = new RequestRateLimiter(TimeSpan.Zero);
        var notFound = Handler((_, _) => Task.FromResult(Response(HttpStatusCode.NotFound)));
        Assert(await Throws<HttpRequestException>(() => Http(notFound).GetStringAsync(page, default)) && notFound.Calls == 1,
            "404 is terminal and sent once"); // 13
        var delays = new List<int>();
        var flaky = Handler((call, _) => Task.FromResult(Response(call < 3 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));
        Assert(await Http(flaky, delays).GetStringAsync(page, default) == "ok" && flaky.Calls == 3 &&
            delays.SequenceEqual(new[] { 0, 1 }), "503 retries twice then succeeds (2/4s schedule indices)"); // 14
        var down = Handler((_, _) => Task.FromResult(Response(HttpStatusCode.ServiceUnavailable)));
        Assert(await Throws<HttpRequestException>(() => Http(down).GetStringAsync(page, default)) && down.Calls == 3,
            "retry cap is three attempts, with no fourth request"); // 15
        var redirect = Handler((_, _) =>
        {
            var response = Response(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://evil.invalid/");
            return Task.FromResult(response);
        });
        Assert(await Throws<HttpRequestException>(() => Http(redirect).GetStringAsync(page, default)) && redirect.Calls == 1,
            "302 rejected without following Location"); // 16
        var large = Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(new byte[5]) }));
        Assert(await Throws<InvalidDataException>(() => Http(large).GetBytesAsync(page, 4, default)),
            "Content-Length over bound rejected"); // 17
        var unknown = Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new TestStream(new byte[5])) }));
        Assert(await Throws<InvalidDataException>(() => Http(unknown).GetBytesAsync(page, 4, default)),
            "unknown-length streaming body cannot bypass bound"); // 18
        var stalled = Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new TestStream(null)) }));
        var slowHttp = new SubtitleCatHttpClient(stalled, origin, limiter, bodyTimeout: TimeSpan.FromMilliseconds(100));
        Assert(await Throws<TimeoutException>(() => slowHttp.GetStringAsync(page, default)) && stalled.Calls == 1,
            "body deadline cancels stalled stream without retry"); // 19
        using var cancel = new CancellationTokenSource();
        var cancelled = Handler((_, token) =>
        {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Response(HttpStatusCode.OK));
        });
        Assert(await Throws<OperationCanceledException>(() => Http(cancelled).GetStringAsync(page, cancel.Token)) && cancelled.Calls == 1,
            "caller cancellation propagates without retry"); // 20

        var convertedSrt = "1\r\n00:00:01,000 --> 00:00:02,000\r\n<b>這是繁體中文</b>，看著辦\r\n\r\n" +
            "2\r\n00:00:03,000 --> 00:00:04,000\r\n第二塊";
        var convertedText = TraditionalToSimplifiedConverter.Convert(convertedSrt);
        Assert(convertedText.Contains("<b>这是繁体中文</b>，看着办", StringComparison.Ordinal) &&
            convertedText.Contains("00:00:01,000 --> 00:00:02,000", StringComparison.Ordinal) &&
            convertedText.Contains("\r\n", StringComparison.Ordinal) &&
            convertedText.Contains("第二塊", StringComparison.Ordinal) == false,
            "offline conversion preserves tags, timestamps and CRLF while replacing cue text"); // 21

        var twDetail = parser.ParseDetail("<a href='movie-zh-TW.srt'>tw</a>", page);
        var convertedId = new SubtitleCatSubtitleId(page.ToString(), "zht", false, true);
        var decodedConvertedId = SubtitleCatSubtitleId.Decode(convertedId.Encode());
        Assert(decodedConvertedId.ConvertTraditionalToSimplified && decodedConvertedId.Language == "zht",
            "converted subtitle identifier round-trips its source language and flag"); // 22
        var legacyRaw = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{page}\nzh-CN\nFalse"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var legacyId = SubtitleCatSubtitleId.Decode(legacyRaw);
        Assert(!legacyId.ConvertTraditionalToSimplified && legacyId.Language == "zh-CN",
            "legacy three-part subtitle identifiers remain valid"); // 23
        var selectedTraditional = SubtitleCatDownloadSelection.Select(twDetail, convertedId);
        Assert(SubtitleCatLanguage.Normalize(selectedTraditional.Language).SiteCode == "zht" &&
            !selectedTraditional.IsOriginal,
            "converted download still selects the traditional source link exactly"); // 24

        var traditionalOnlyHandler = new RequestFakeHandler((request, _) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("search=", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<a href='/subs/123/movie.html'>Movie</a>", Encoding.UTF8, "text/html")
                });
            }
            if (url.EndsWith("/subs/123/movie.html", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<a href='/subs/123/movie-zh-TW.srt'>Traditional</a>", Encoding.UTF8, "text/html")
                });
            }
            if (url.EndsWith("movie-zh-TW.srt", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(convertedSrt, Encoding.UTF8, "application/x-subrip")
                });
            }
            return Task.FromResult(Response(HttpStatusCode.NotFound));
        });
        var traditionalOnlyHttp = Http(traditionalOnlyHandler);
        var expansionConfig = new PluginConfiguration();
        var expansionDownloader = new SubtitleCatDownloader(traditionalOnlyHttp, parser, new SrtValidator(), expansionConfig);
        var expansionProvider = new SubtitleCatProvider(traditionalOnlyHttp, parser, expansionDownloader, expansionConfig);
        var traditionalOnlyResults = (await expansionProvider.Search(
            new SubtitleSearchRequest { Name = "Movie", Language = "zh-CN" }, default)).ToList();
        Assert(traditionalOnlyResults.Count == 2 &&
            traditionalOnlyResults.All(result => result.ThreeLetterISOLanguageName == "zho"),
            "simplified search returns traditional original and derived simplified candidates"); // 25
        var derivedResult = traditionalOnlyResults.Single(result => result.Name.Contains("繁體轉簡體", StringComparison.Ordinal));
        var traditionalResult = traditionalOnlyResults.Single(result => result.Name.Contains("繁體中文", StringComparison.Ordinal) &&
            !result.Name.Contains("轉", StringComparison.Ordinal));
        var derivedId = SubtitleCatSubtitleId.Decode(derivedResult.Id);
        var traditionalId = SubtitleCatSubtitleId.Decode(traditionalResult.Id);
        Assert(derivedId.ConvertTraditionalToSimplified && derivedId.Language == "zht" &&
            !traditionalId.ConvertTraditionalToSimplified && traditionalId.Language == "zht",
            "search result identifiers distinguish original and converted traditional variants"); // 26
        var downloadedResponse = await expansionProvider.GetSubtitles(derivedResult.Id, default);
        using var downloadedStream = downloadedResponse.Stream;
        using var downloadedReader = new StreamReader(downloadedStream, Encoding.UTF8);
        var downloadedText = await downloadedReader.ReadToEndAsync();
        Assert(downloadedText.Contains("这是繁体", StringComparison.Ordinal) &&
            downloadedText.Contains("00:00:01,000 --> 00:00:02,000", StringComparison.Ordinal),
            "end-to-end fake download converts traditional SRT and keeps its timeline"); // 27

        var bilingualHandler = new RequestFakeHandler((request, _) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("search=", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<a href='/subs/124/movie.html'>Movie</a>", Encoding.UTF8, "text/html")
                });
            }
            if (url.EndsWith("/subs/124/movie.html", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<a href='/subs/124/movie-zh-CN.srt'>Simplified</a>" +
                        "<a href='/subs/124/movie-zh-TW.srt'>Traditional</a>", Encoding.UTF8, "text/html")
                });
            }
            return Task.FromResult(Response(HttpStatusCode.NotFound));
        });
        var bilingualHttp = Http(bilingualHandler);
        var bilingualProvider = new SubtitleCatProvider(
            bilingualHttp, parser,
            new SubtitleCatDownloader(bilingualHttp, parser, new SrtValidator(), expansionConfig),
            expansionConfig);
        var bilingualResults = (await bilingualProvider.Search(
            new SubtitleSearchRequest { Name = "Movie", Language = "zho" }, default)).ToList();
        Assert(bilingualResults.Count == 2 &&
            bilingualResults.All(result => !result.Name.Contains("繁體轉簡體", StringComparison.Ordinal)),
            "when an original simplified subtitle exists, traditional original is kept without redundant conversion"); // 28

        // --- Episode / malformed-page robustness paths (deterministic fake HTTP) ---
        // 29: Search returns an empty result set when the search page has no detail links.
        var emptySearchHandler = new RequestFakeHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><body>No subtitles here</body></html>", Encoding.UTF8, "text/html")
        }));
        var emptySearchHttp = Http(emptySearchHandler);
        var emptySearchProvider = new SubtitleCatProvider(
            emptySearchHttp, parser,
            new SubtitleCatDownloader(emptySearchHttp, parser, new SrtValidator(), expansionConfig),
            expansionConfig);
        var emptySearchResults = (await emptySearchProvider.Search(
            new SubtitleSearchRequest { Name = "Nobody", Language = "zh-CN" }, default)).ToList();
        Assert(emptySearchResults.Count == 0, "search with zero detail links returns no candidates instead of crashing");

        // 30: A malformed detail page (truncated/garbled HTML, no anchor links) must not
        // throw out of Search; detail expansion degrades to an empty candidate list.
        var malformedDetailHandler = new RequestFakeHandler((request, _) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("search=", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<a href='/subs/125/episode.html'>Episode S01E01</a>", Encoding.UTF8, "text/html")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body><a href='='>broken", Encoding.UTF8, "text/html")
            });
        });
        var malformedHttp = Http(malformedDetailHandler);
        var malformedProvider = new SubtitleCatProvider(
            malformedHttp, parser,
            new SubtitleCatDownloader(malformedHttp, parser, new SrtValidator(), expansionConfig),
            expansionConfig);
        var malformedResults = (await malformedProvider.Search(
            new SubtitleSearchRequest { Name = "Episode", ParentIndexNumber = 1, IndexNumber = 1, Language = "zh-CN" }, default)).ToList();
        Assert(malformedResults.Count == 0, "malformed detail HTML yields no candidates without an unhandled exception");

        // 31: Detail page 404 during expansion: provider still returns an empty list, not a crash.
        var detail404Handler = new RequestFakeHandler((request, _) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("search=", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<a href='/subs/126/episode.html'>Episode S01E02</a>", Encoding.UTF8, "text/html")
                });
            }

            return Task.FromResult(Response(HttpStatusCode.NotFound));
        });
        var detail404Http = Http(detail404Handler);
        var detail404Provider = new SubtitleCatProvider(
            detail404Http, parser,
            new SubtitleCatDownloader(detail404Http, parser, new SrtValidator(), expansionConfig),
            expansionConfig);
        var detail404Results = (await detail404Provider.Search(
            new SubtitleSearchRequest { Name = "Episode", ParentIndexNumber = 1, IndexNumber = 2, Language = "zh-CN" }, default)).ToList();
        Assert(detail404Results.Count == 0, "detail 404 during expansion returns empty candidates");

        // 32: Download of an invalid SRT payload (HTML error page) rejects with InvalidDataException
        // and never produces a half-installed subtitle stream.
        var invalidSrtHandler = new RequestFakeHandler((request, _) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("search=", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<a href='/subs/127/ep.html'>Ep S01E03</a>", Encoding.UTF8, "text/html")
                });
            }

            if (url.EndsWith("/subs/127/ep.html", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<a href='/subs/127/ep-zh-TW.srt'>Traditional</a>", Encoding.UTF8, "text/html")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body>error page, not an SRT</body></html>", Encoding.UTF8, "text/html")
            });
        });
        var invalidSrtHttp = Http(invalidSrtHandler);
        var invalidSrtDownloader = new SubtitleCatDownloader(invalidSrtHttp, parser, new SrtValidator(), expansionConfig);
        var invalidSrtProvider = new SubtitleCatProvider(invalidSrtHttp, parser, invalidSrtDownloader, expansionConfig);
        var invalidSrtResults = (await invalidSrtProvider.Search(
            new SubtitleSearchRequest { Name = "Ep", ParentIndexNumber = 1, IndexNumber = 3, Language = "zh-CN" }, default)).ToList();
        Assert(invalidSrtResults.Count == 2, "traditional source and converted candidate still enumerated");
        var invalidSrtId = invalidSrtResults[0].Id;
        Assert(await Throws<InvalidDataException>(() => invalidSrtProvider.GetSubtitles(invalidSrtId, default)),
            "invalid SRT (HTML error page) download is rejected without a usable subtitle stream");

        // 33: Download selection with no matching variant on the detail page fails as InvalidDataException
        // rather than silently returning the wrong language or original track.
        var noVariantHandler = new RequestFakeHandler((request, _) =>
        {
            var url = request.RequestUri!.ToString();
            if (url.EndsWith("/subs/128/ep.html", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<a href='/subs/128/ep-eng.srt'>English</a>", Encoding.UTF8, "text/html")
                });
            }

            return Task.FromResult(Response(HttpStatusCode.NotFound));
        });
        var noVariantHttp = Http(noVariantHandler);
        var noVariantDownloader = new SubtitleCatDownloader(noVariantHttp, parser, new SrtValidator(), expansionConfig);
        var noVariantId = new SubtitleCatSubtitleId(
            new Uri(origin, "subs/128/ep.html").ToString(), "zht", false).Encode();
        Assert(await Throws<InvalidDataException>(() => noVariantDownloader.DownloadAsync(noVariantId, default)),
            "missing requested variant on detail page rejects instead of falling back to another language");

        Console.WriteLine($"PASS: {count} directed offline C# cases (no live network)");
        return 0;

        IReadOnlyList<SubtitleCatDownloadLink> Parse(string href) =>
            parser.ParseDetail($"<a href='{href}'>download</a>", page).Downloads;
        SubtitleCatHttpClient Http(HttpMessageHandler handler, List<int>? retryIndices = null) =>
            new(handler, origin, limiter, backoff: (attempt, token) =>
            {
                token.ThrowIfCancellationRequested();
                retryIndices?.Add(attempt);
                return Task.CompletedTask;
            });
    }

    private static string ReadFixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    private static HttpResponseMessage Response(HttpStatusCode status) => new(status) { Content = new StringContent("ok") };
    private static FakeHandler Handler(Func<int, CancellationToken, Task<HttpResponseMessage>> send) => new(send);
    private static async Task<bool> Throws<T>(Func<Task> action) where T : Exception
    {
        try { await action(); return false; }
        catch (T) { return true; }
    }
    private static bool ThrowsSync<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }
    private void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"FAIL: {message}");
        Console.WriteLine($"PASS {++count:00}: {message}");
    }

    private sealed class FakeHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(++Calls, cancellationToken);
    }

    private sealed class RequestFakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class TestStream(byte[]? bytes) : Stream
    {
        private int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (bytes is null)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(buffer.Length, bytes.Length - position);
            bytes.AsMemory(position, length).CopyTo(buffer);
            position += length;
            return length;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
