using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ExternalAPIs;
using ExternalAPIs.Kick;
using Livestream.Monitor.Core;
using Livestream.Monitor.Model.ApiClients;
using NSubstitute;
using Xunit;

namespace Livestream.Monitor.Tests;

public sealed class CacheHandlerShould : IDisposable
{
    private readonly string cachePath = Path.Combine(Path.GetTempPath(), $"Livestream.Monitor.Cache-{Guid.NewGuid():N}.bin");

    public void Dispose() => File.Delete(cachePath);

    [Fact]
    public async Task KeepTheCachedDataForTheNextSession()
    {
        var expiresAt = new DateTimeOffset(2026, 12, 30, 1, 2, 3, TimeSpan.Zero);
        var videoIds = new Dictionary<string, IReadOnlyList<string>> { ["UC1"] = ["a", "b"], ["UC2"] = [] };

        var language = new StreamLanguage("en-IN", "English (India)");
        var expiredLanguages = new CachedStreamLanguages(DateTimeOffset.UnixEpoch, [new StreamLanguage("en", "English")]);
        // Without stream languages the file has the layout earlier versions write and read.
        new CacheHandler(cachePath).Update(_ => new Cache(new KickAppAccessToken("token", expiresAt), videoIds));
        var handler = new CacheHandler(cachePath);
        Assert.Equal(new KickAppAccessToken("token", expiresAt), handler.Cache.KickAppAccessToken);
        Assert.Null(handler.Cache.KickStreamLanguages);
        handler.Update(cache => cache with { KickStreamLanguages = expiredLanguages });

        var client = Substitute.For<IKickReadonlyClient>();
        var response = new TaskCompletionSource<List<StreamLanguage>>();
        client.GetStreamLanguages().Returns(response.Task);
        var api = new KickApiClient(client, handler);
        var first = api.GetStreamLanguages();
        var concurrent = api.GetStreamLanguages();
        response.SetResult([language]);
        Assert.Equal(language, Assert.Single(await first));
        Assert.Equal(language, Assert.Single(await concurrent));

        var nextSession = new CacheHandler(cachePath);
        Assert.Equal(language, Assert.Single(await new KickApiClient(client, nextSession).GetStreamLanguages()));
        await client.Received(1).GetStreamLanguages();

        var cache = nextSession.Cache;
        Assert.Equal(new KickAppAccessToken("token", expiresAt), cache.KickAppAccessToken);
        Assert.Equal(["a", "b"], cache.YouTubeLivestreamVideoIds["UC1"]);
        Assert.Empty(cache.YouTubeLivestreamVideoIds["UC2"]);
    }

    [Fact]
    public void StartEmptyFromAnUnreadableCacheAndReplaceIt()
    {
        File.WriteAllBytes(cachePath, [1, 0, 0, 0, 1, 200]);
        var handler = new CacheHandler(cachePath);

        Assert.Null(handler.Cache.KickAppAccessToken);
        Assert.Empty(handler.Cache.YouTubeLivestreamVideoIds);

        handler.Update(cache => cache with { KickAppAccessToken = new KickAppAccessToken("token", DateTimeOffset.UnixEpoch) });

        Assert.Equal("token", new CacheHandler(cachePath).Cache.KickAppAccessToken.Token);
    }
}
