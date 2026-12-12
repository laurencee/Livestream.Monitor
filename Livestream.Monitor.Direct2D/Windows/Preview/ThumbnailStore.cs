namespace Livestream.Monitor.Direct2D.Windows.Preview;

/// <summary>
/// Downloads thumbnails and keeps their encoded bytes, most recently used first, within a fixed byte budget.
/// Encoded thumbnails are tens to hundreds of kilobytes; decoding happens only for the image being shown.
/// </summary>
internal sealed class ThumbnailStore(Action loaded) : IDisposable
{
    private const int MaximumThumbnailBytes = 4 * 1024 * 1024;
    private const long MaximumCachedBytes = 8 * 1024 * 1024;
    private const int MaximumConcurrentDownloads = 4;
    private const long RetryMilliseconds = 30_000;
    // Live thumbnails keep their address while the platform replaces the image every few minutes, so every image is
    // downloaded again after this.
    private const long RefreshMilliseconds = 5 * 60_000;
    // Twitch redirects a live thumbnail to this stand-in image until the stream has a frame to show.
    private const string TwitchPlaceholderUrl = "https://static-cdn.jtvnw.net/ttv-static/404_preview-";
    private readonly HttpClient client = new() { MaxResponseContentBufferSize = MaximumThumbnailBytes };
    private readonly SemaphoreSlim downloads = new(MaximumConcurrentDownloads);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, Thumbnail> thumbnails = [];
    private long cachedBytes;
    private bool disposed;

    /// <summary>
    /// The encoded image, or null while it first downloads or after a failed download (retried later). A refreshed image
    /// replaces the previous one once downloaded.
    /// </summary>
    public byte[]? Get(string url)
    {
        // Only downloadable URLs are kept, so a kept one is not parsed again.
        if (!thumbnails.TryGetValue(url, out var thumbnail))
        {
            var downloadable = Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

            if (!downloadable) return null;

            thumbnail = new Thumbnail();
            thumbnails.Add(url, thumbnail);
        }

        var now = Environment.TickCount64;

        thumbnail.LastUse = now;
        var current = thumbnail.Encoded != null && now < thumbnail.RefreshAt;
        if (current || thumbnail.Downloading || now < thumbnail.RetryAt) return thumbnail.Encoded;

        thumbnail.Downloading = true;
        _ = Download(url, thumbnail);
        return thumbnail.Encoded;
    }

    /// <summary>Downloads an image, or returns null when the platform serves a stand-in image instead.</summary>
    public static async Task<byte[]?> FindImage(HttpClient client, Uri url, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var finalUrl = response.RequestMessage?.RequestUri?.AbsoluteUri;
        if (finalUrl?.StartsWith(TwitchPlaceholderUrl, StringComparison.OrdinalIgnoreCase) == true) return null;

        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        disposed = true;
        lifetime.Cancel();
        client.Dispose();
        thumbnails.Clear();
        lifetime.Dispose();
        downloads.Dispose();
    }

    private async Task Download(string url, Thumbnail thumbnail)
    {
        var token = lifetime.Token;
        try
        {
            await downloads.WaitAsync(token);
            try
            {
                var encoded = await FindImage(client, new Uri(url), token);

                // The continuation runs on the UI thread, which owns the dictionary.
                if (disposed || !thumbnails.TryGetValue(url, out var current) || current != thumbnail) return;

                if (encoded == null)
                {
                    thumbnail.RetryAt = Environment.TickCount64 + RetryMilliseconds;
                    return;
                }

                cachedBytes += encoded.Length - (thumbnail.Encoded?.Length ?? 0);
                thumbnail.Encoded = encoded;
                thumbnail.RefreshAt = Environment.TickCount64 + RefreshMilliseconds;
                EvictOverBudget(url);
                loaded();
            }
            finally
            {
                if (!disposed) downloads.Release();
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            // Unavailable remote thumbnails leave the preview empty; the stream's text and actions stay usable.
            thumbnail.RetryAt = Environment.TickCount64 + RetryMilliseconds;
        }
        finally
        {
            thumbnail.Downloading = false;
        }
    }

    // Releases the least recently used downloaded thumbnails, never the one just added, until the store is within its budget.
    private void EvictOverBudget(string keep)
    {
        while (cachedBytes > MaximumCachedBytes)
        {
            var oldest = thumbnails
                .Where(pair => pair.Value.Encoded != null && pair.Key != keep)
                .MinBy(pair => pair.Value.LastUse);

            if (oldest.Key == null) return;

            cachedBytes -= oldest.Value.Encoded!.Length;
            thumbnails.Remove(oldest.Key);
        }
    }

    private sealed class Thumbnail
    {
        public byte[]? Encoded;
        public bool Downloading;
        public long RetryAt;
        public long RefreshAt;
        public long LastUse;
    }
}
