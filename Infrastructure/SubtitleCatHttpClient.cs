using System.Net;
using System.Text;

namespace Jellyfin.Plugin.SubtitleCat.Infrastructure;

public sealed class SubtitleCatHttpClient
{
    private const int MaxHtmlBytes = 2 * 1024 * 1024;
    private const int AbsoluteMaxBytes = 10 * 1024 * 1024;
    private static readonly RequestRateLimiter SharedLimiter = new(TimeSpan.FromSeconds(2));
    // Owned by this implementation: neither host DI nor callers can enable redirects.
    private static readonly SocketsHttpHandler Transport = new()
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        UseCookies = false,
        UseProxy = false,
        Credentials = null,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    private readonly HttpClient client;
    private readonly Uri origin;
    private readonly RequestRateLimiter rateLimiter;
    private readonly TimeSpan headerTimeout;
    private readonly TimeSpan bodyTimeout;
    private readonly Func<int, CancellationToken, Task> backoff;

    public SubtitleCatHttpClient(Uri origin)
        : this(Transport, origin, SharedLimiter)
    {
    }

    // Internal fake-handler seam for the linked-source offline test executable only.
    internal SubtitleCatHttpClient(
        HttpMessageHandler handler,
        Uri origin,
        RequestRateLimiter rateLimiter,
        TimeSpan? headerTimeout = null,
        TimeSpan? bodyTimeout = null,
        Func<int, CancellationToken, Task>? backoff = null)
    {
        this.origin = SubtitleCatUriPolicy.ParseOrigin(origin.ToString());
        client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        this.rateLimiter = rateLimiter;
        this.headerTimeout = headerTimeout ?? TimeSpan.FromSeconds(30);
        this.bodyTimeout = bodyTimeout ?? TimeSpan.FromSeconds(60);
        this.backoff = backoff ?? ((attempt, token) => Task.Delay(
            TimeSpan.FromSeconds(Math.Min(30, 2 * Math.Pow(2, attempt))), token));
    }

    public async Task<string> GetStringAsync(Uri uri, CancellationToken cancellationToken)
    {
        var payload = await GetBytesAsync(uri, MaxHtmlBytes, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(payload.Bytes);
    }

    public async Task<SubtitleCatDownloadResponse> GetBytesAsync(Uri uri, int maxBytes, CancellationToken cancellationToken)
    {
        if (maxBytes <= 0 || maxBytes > AbsoluteMaxBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        using var response = await SendAsync(uri, cancellationToken).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length > maxBytes)
        {
            throw new InvalidDataException("SubtitleCat response exceeds the byte limit.");
        }

        // ResponseHeadersRead does not time out the body: keep a distinct linked
        // deadline alive through stream acquisition AND every incremental read.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(bodyTimeout);
        try
        {
            using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var destination = new MemoryStream();
            var buffer = new byte[8192];
            while (true)
            {
                var count = await source.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
                if (count == 0) break;
                if (destination.Length + count > maxBytes)
                {
                    throw new InvalidDataException("SubtitleCat response exceeds the byte limit.");
                }

                destination.Write(buffer, 0, count);
            }

            return new SubtitleCatDownloadResponse(response.Content.Headers.ContentType?.MediaType, destination.ToArray());
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("SubtitleCat body read exceeded its deadline.", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, CancellationToken cancellationToken)
    {
        SubtitleCatUriPolicy.RequireSameOrigin(origin, uri);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await rateLimiter.WaitAsync(cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(headerTimeout);
            HttpResponseMessage response;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.UserAgent.ParseAdd("dsbot-subtitlecat/1.0");
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt == 2) throw new TimeoutException("SubtitleCat response headers exceeded their deadline.", ex);
                await backoff(attempt, cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (HttpRequestException ex) when (attempt < 2 && ex.StatusCode is null)
            {
                await backoff(attempt, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // Status failures are intentionally OUTSIDE the transport exception catch.
            // Thus a terminal 404 is never accidentally treated as a network retry.
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            response.Dispose();
            if (!IsRetryable(status) || attempt == 2)
            {
                // Includes all 3xx: no redirect is ever followed, even same-origin.
                throw new HttpRequestException($"SubtitleCat returned {(int)status} ({status}).", null, status);
            }

            await backoff(attempt, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Unreachable retry state.");
    }

    private static bool IsRetryable(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
        HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or
        HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
}

public sealed record SubtitleCatDownloadResponse(string? ContentType, byte[] Bytes);
