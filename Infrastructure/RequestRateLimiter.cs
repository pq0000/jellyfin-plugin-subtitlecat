namespace Jellyfin.Plugin.SubtitleCat.Infrastructure;

public sealed class RequestRateLimiter : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TimeSpan minimumInterval;
    private DateTimeOffset nextAllowedAt = DateTimeOffset.MinValue;

    public RequestRateLimiter(TimeSpan minimumInterval)
    {
        if (minimumInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumInterval));
        }

        this.minimumInterval = minimumInterval;
    }

    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var delay = nextAllowedAt - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            nextAllowedAt = DateTimeOffset.UtcNow + minimumInterval;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}
