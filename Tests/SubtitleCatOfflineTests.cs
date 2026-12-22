using System.Net;
using System.Text;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;
using Jellyfin.Plugin.SubtitleCat.Models;
using Jellyfin.Plugin.SubtitleCat.Parsing;
using MediaBrowser.Controller.Subtitles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Plugin.SubtitleCat.Tests;

// Exactly 20 directed cases, all using local strings or a fake HTTP handler.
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
        Assert(valid.IsValid && valid.CueCount == 2 &&
            validator.Validate(new byte[] { 0xff }, "text/plain", 1024).Error == "INVALID_UTF8" &&
            !validator.Validate(Encoding.UTF8.GetBytes("<html>error</html>"), "text/html", 1024).IsValid,
            "BOM SRT accepted, invalid UTF8 and HTML rejected"); // 8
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

        Console.WriteLine($"PASS: {count} directed offline C# cases (no live network)");
        return 0;

        IReadOnlyList<SubtitleCatDownloadLink> Parse(string href) =>
            parser.ParseDetail($"<a href='{href}'>download</a>", page).Downloads;
        SubtitleCatHttpClient Http(FakeHandler handler, List<int>? retryIndices = null) =>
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
