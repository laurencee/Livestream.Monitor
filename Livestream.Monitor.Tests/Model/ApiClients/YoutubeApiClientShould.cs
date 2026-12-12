using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ExternalAPIs;
using ExternalAPIs.Youtube;
using ExternalAPIs.Youtube.Dto;
using ExternalAPIs.Youtube.Query;
using Livestream.Monitor.Core;
using Livestream.Monitor.Model.ApiClients;
using Livestream.Monitor.Model.Monitoring;
using NSubstitute;
using Xunit;

namespace Livestream.Monitor.Tests.Model.ApiClients;

public sealed class YoutubeApiClientShould : IDisposable
{
    private const string ChannelId = "UCchannel";
    private const int QuickCheckEntries = 5;
    private const int CompleteCheckEntries = 50;

    private readonly IYoutubeReadonlyClient youtubeClient = Substitute.For<IYoutubeReadonlyClient>();
    private readonly string cachePath = Path.Combine(Path.GetTempPath(), $"Livestream.Monitor.Cache-{Guid.NewGuid():N}.bin");
    private readonly YoutubeApiClient sut;

    public YoutubeApiClientShould()
    {
        sut = new YoutubeApiClient(youtubeClient, new CacheHandler(cachePath));
        sut.AddChannelWithoutQuerying(new ChannelIdentifier(sut, ChannelId) { DisplayName = "@channel" });
    }

    public void Dispose() => File.Delete(cachePath);

    [Fact]
    public async Task QuicklyCheckOnlyTheLastCompleteCheckEntriesInLaterSessions()
    {
        RespondWith(liveVideos: [], playlistVideoIds: ["new", "old"]);
        await sut.QueryChannelsQuickly(CancellationToken.None);
        await sut.QueryChannels(CancellationToken.None);

        await youtubeClient.Received(1).GetLivestreamPlaylistVideoIds(ChannelId, QuickCheckEntries, Arg.Any<CancellationToken>());
        await youtubeClient.Received(1).GetLivestreamPlaylistVideoIds(ChannelId, CompleteCheckEntries, Arg.Any<CancellationToken>());
        youtubeClient.ClearReceivedCalls();

        await StartNextSession(ChannelId).QueryChannelsQuickly(CancellationToken.None);

        await youtubeClient.DidNotReceive().GetLivestreamPlaylistVideoIds(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        await youtubeClient.Received(1).GetLiveVideos(
            Arg.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(new[] { "new", "old" })),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepTheEarlierEntriesOfAChannelWhoseCompleteCheckFailed()
    {
        RespondWith(liveVideos: [], playlistVideoIds: ["new", "old"]);
        await sut.QueryChannels(CancellationToken.None);

        youtubeClient.GetLivestreamPlaylistVideoIds(ChannelId, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<List<string>>(new TimeoutException("Timed out.")));
        var failedCheck = await sut.QueryChannels(CancellationToken.None);
        youtubeClient.ClearReceivedCalls();

        await StartNextSession(ChannelId).QueryChannelsQuickly(CancellationToken.None);

        Assert.NotNull(Assert.Single(failedCheck).FailedQueryException);
        await youtubeClient.Received(1).GetLiveVideos(
            Arg.Is<IReadOnlyCollection<string>>(x => x.SequenceEqual(new[] { "new", "old" })),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepTheEntriesOfAChannelAddedDuringACompleteCheck()
    {
        const string AddedChannelId = "UCadded";
        RespondWith(liveVideos: [], playlistVideoIds: ["new"]);
        var playlist = new TaskCompletionSource<List<string>>();
        youtubeClient.GetLivestreamPlaylistVideoIds(ChannelId, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(playlist.Task);
        var addedChannel = new ChannelsRoot { Items = [new Channel { Id = AddedChannelId }] };
        youtubeClient.GetChannelDetailsFromHandle("added", Arg.Any<CancellationToken>()).Returns(addedChannel);

        var completeCheck = sut.QueryChannels(CancellationToken.None);
        await sut.AddChannel(new ChannelIdentifier(sut, "added"));
        playlist.SetResult(["old"]);
        await completeCheck;
        youtubeClient.ClearReceivedCalls();

        await StartNextSession(AddedChannelId).QueryChannelsQuickly(CancellationToken.None);

        await youtubeClient.DidNotReceive().GetLivestreamPlaylistVideoIds(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ShareTheKnownVideoLookupOfConcurrentChecks()
    {
        RespondWith(liveVideos: [], playlistVideoIds: ["new", "old"]);
        await sut.QueryChannels(CancellationToken.None);

        var lookup = new TaskCompletionSource<List<Video>>();
        youtubeClient.GetLiveVideos(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(lookup.Task);
        youtubeClient.ClearReceivedCalls();
        var quickCheck = sut.QueryChannelsQuickly(CancellationToken.None);
        var completeCheck = sut.QueryChannels(CancellationToken.None);
        lookup.SetResult([]);
        await Task.WhenAll(quickCheck, completeCheck);

        await youtubeClient.Received(1).GetLiveVideos(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());

        // Later checks look the known videos up again.
        youtubeClient.ClearReceivedCalls();
        await sut.QueryChannelsQuickly(CancellationToken.None);
        await sut.QueryChannelsQuickly(CancellationToken.None);

        await youtubeClient.Received(2).GetLiveVideos(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ForgetTheEntriesOfAChannelNoLongerFollowed()
    {
        RespondWith(liveVideos: [], playlistVideoIds: ["new"]);
        await sut.QueryChannels(CancellationToken.None);
        await sut.RemoveChannel(new ChannelIdentifier(sut, ChannelId));
        await sut.QueryChannels(CancellationToken.None);
        youtubeClient.ClearReceivedCalls();

        await StartNextSession(ChannelId).QueryChannelsQuickly(CancellationToken.None);

        await youtubeClient.Received(1).GetLivestreamPlaylistVideoIds(ChannelId, QuickCheckEntries, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReportAKnownLiveVideoBeyondThePlaylistEntriesOnlyFromAQuickCheckWithWidescreenThumbnails()
    {
        RespondWith(liveVideos: [CreateLiveVideo("deep")], playlistVideoIds: ["deep"]);
        await sut.QueryChannels(CancellationToken.None);
        RespondWith(liveVideos: [CreateLiveVideo("deep")], playlistVideoIds: ["new"]);

        var quick = await sut.QueryChannelsQuickly(CancellationToken.None);
        var complete = await sut.QueryChannels(CancellationToken.None);

        var quickResult = Assert.Single(quick);
        Assert.Null(quickResult.FailedQueryException);
        Assert.True(quickResult.LivestreamModel.Live);
        Assert.Equal("deep", quickResult.LivestreamModel.Id);
        Assert.Equal("https://example.com/deep-medium.jpg", quickResult.LivestreamModel.ThumbnailUrls.Large);
        Assert.Equal("https://example.com/deep-medium.jpg", quickResult.LivestreamModel.ThumbnailUrls.Small);
        var completeResult = Assert.Single(complete);
        Assert.Null(completeResult.FailedQueryException);
        Assert.False(completeResult.LivestreamModel.Live);
    }

    [Fact]
    public async Task ListVodsOfATypeWithoutRepeatedChannelLookupsOrErrorsForNoneWithStartDatesAndWidescreenPreviews()
    {
        // A followed channel's playlist comes from its ID; YouTube has no playlist for a type the channel lacks.
        var notFound = new HttpRequestWithStatusException(HttpStatusCode.NotFound, "Not found.");
        youtubeClient.GetPlaylistItems(Arg.Is<PlaylistItemsQuery>(query => query.PlaylistId == "UUSHchannel"), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<PlaylistItemsRoot>(notFound));

        var shorts = await sut.GetVods(new VodQuery { StreamDisplayName = "@channel", VodTypes = ["Shorts"] });

        Assert.Empty(shorts.Vods);
        Assert.False(shorts.HasNextPage);

        // Another channel's handle is looked up once, and an empty page needs no video lookup.
        youtubeClient.GetChannelDetailsFromHandle("@other", Arg.Any<CancellationToken>())
            .Returns(new ChannelsRoot { Items = [new Channel { Id = "UCother" }] });
        youtubeClient.GetPlaylistItems(Arg.Is<PlaylistItemsQuery>(query => query.PlaylistId == "UULPother"), Arg.Any<CancellationToken>())
            .Returns(new PlaylistItemsRoot { Items = [] });

        var popularQuery = new VodQuery { StreamDisplayName = "@other", VodTypes = ["Videos"], SortOrder = VodSortOrder.Popular };
        await sut.GetVods(popularQuery);
        var popular = await sut.GetVods(popularQuery);

        Assert.Empty(popular.Vods);
        await youtubeClient.Received(1).GetChannelDetailsFromHandle("@other", Arg.Any<CancellationToken>());
        await youtubeClient.DidNotReceive().GetChannelDetailsFromIds(Arg.Any<List<string>>(), Arg.Any<CancellationToken>());
        await youtubeClient.DidNotReceive().GetVideosDetails(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());

        // Streams date from their start, or their scheduled start while upcoming; uploads date from publishing.
        var published = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var started = published.AddDays(3);
        var pastStream = new LiveStreamingDetails { ScheduledStartTime = published.AddDays(2), ActualStartTime = started };
        var past = CreateVod("past", "none", published, pastStream);
        past.Snippet.Thumbnails.Maxres = new ThumbnailResolution { Url = "https://example.com/past-maxres.jpg" };
        youtubeClient.GetPlaylistItems(Arg.Is<PlaylistItemsQuery>(query => query.PlaylistId == "UULVchannel"), Arg.Any<CancellationToken>())
            .Returns(new PlaylistItemsRoot { Items = [CreatePlaylistItem("past"), CreatePlaylistItem("upcoming"), CreatePlaylistItem("upload")] });
        youtubeClient.GetVideosDetails(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(new VideosRoot
            {
                Items =
                [
                    past,
                    CreateVod("upcoming", "upcoming", published, new LiveStreamingDetails { ScheduledStartTime = started }),
                    CreateVod("upload", "none", published, streamDetails: null),
                ],
            });

        var streams = await sut.GetVods(new VodQuery { StreamDisplayName = "@channel", VodTypes = ["Streams"] });

        Assert.Equal([started, started, published], streams.Vods.Select(vod => vod.RecordedAt));
        string[] previews =
        [
            "https://example.com/past-maxres.jpg",
            "https://example.com/upcoming-medium.jpg",
            "https://example.com/upload-medium.jpg",
        ];

        Assert.Equal(previews, streams.Vods.Select(vod => vod.PreviewImage));
    }

    private void RespondWith(List<Video> liveVideos, List<string> playlistVideoIds)
    {
        youtubeClient.GetLivestreamPlaylistVideoIds(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => playlistVideoIds.ToList());
        youtubeClient.GetLiveVideos(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(call => liveVideos.Where(x => call.Arg<IReadOnlyCollection<string>>().Contains(x.Id)).ToList());
    }

    private YoutubeApiClient StartNextSession(string channelId)
    {
        var nextSession = new YoutubeApiClient(youtubeClient, new CacheHandler(cachePath));
        nextSession.AddChannelWithoutQuerying(new ChannelIdentifier(nextSession, channelId));
        return nextSession;
    }

    private static Video CreateLiveVideo(string id) => new()
    {
        Id = id,
        Snippet = new VideoSnippet
        {
            LiveBroadcastContent = "live",
            ChannelTitle = "channel",
            Title = "stream",
            Thumbnails = CreateThumbnails(id),
        },
        LiveStreamingDetails = new LiveStreamingDetails { ActualStartTime = DateTimeOffset.UtcNow },
    };

    private static PlaylistItem CreatePlaylistItem(string videoId) => new() { ContentDetails = new PlaylistItemContentDetails { VideoId = videoId } };

    private static Video CreateVod(string id, string broadcast, DateTimeOffset publishedAt, LiveStreamingDetails streamDetails) => new()
    {
        Id = id,
        Snippet = new VideoSnippet
        {
            LiveBroadcastContent = broadcast,
            PublishedAt = publishedAt,
            Title = id,
            Description = "",
            Thumbnails = CreateThumbnails(id),
        },
        ContentDetails = new VideoContentDetails { Duration = "PT1H" },
        Statistics = new Statistics(),
        LiveStreamingDetails = streamDetails,
    };

    // Default and high are YouTube's 4:3 sizes, which previews skip.
    private static Thumbnails CreateThumbnails(string id) => new()
    {
        Default = new ThumbnailResolution { Url = $"https://example.com/{id}-default.jpg" },
        Medium = new ThumbnailResolution { Url = $"https://example.com/{id}-medium.jpg" },
        High = new ThumbnailResolution { Url = $"https://example.com/{id}-high.jpg" },
    };
}
