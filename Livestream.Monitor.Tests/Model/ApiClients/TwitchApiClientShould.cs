using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ExternalAPIs;
using ExternalAPIs.TwitchTv.Helix;
using ExternalAPIs.TwitchTv.Helix.Dto;
using ExternalAPIs.TwitchTv.Helix.Query;
using Livestream.Monitor.Core.Settings;
using Livestream.Monitor.Model;
using Livestream.Monitor.Model.ApiClients;
using Livestream.Monitor.Model.Monitoring;
using NSubstitute;
using Xunit;

namespace Livestream.Monitor.Tests.Model.ApiClients;

public sealed class TwitchApiClientShould
{
    private const string ChannelId = "12345";
    private readonly ITwitchTvHelixReadonlyClient client = Substitute.For<ITwitchTvHelixReadonlyClient>();
    private readonly TwitchApiClient sut;

    public TwitchApiClientShould()
    {
        sut = new TwitchApiClient(client, Substitute.For<ISettingsHandler>());
        client.GetUsers(Arg.Any<GetUsersQuery>(), Arg.Any<CancellationToken>()).Returns(new List<User>());
    }

    [Theory]
    [InlineData("Saved_Name42", null, "saved_name42")]
    [InlineData("x", null, "x")]
    [InlineData("한동숙", "known_login", "known_login")]
    [InlineData("OldName", "known_login", "known_login")]
    public async Task UseTheSavedNameOrLoginForUrlsWithoutLookingUpTheAccount(string displayName, string savedLogin, string expectedLogin)
    {
        var stream = CreateStream(displayName);
        stream.ChannelIdentifier.TwitchLogin = savedLogin;

        Assert.Equal($"https://www.twitch.tv/{expectedLogin}/", await stream.GetStreamUrl());
        Assert.Equal($"https://www.twitch.tv/{expectedLogin}/chat?popout=true", await stream.GetChatUrl());
        await client.DidNotReceive().GetUsers(Arg.Any<GetUsersQuery>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("한동숙")]
    [InlineData("bad/name")]
    public async Task ReportAnUnavailableAccountWhenItsLoginCannotBeRecovered(string displayName)
    {
        var stream = CreateStream(displayName);

        await Assert.ThrowsAsync<InvalidOperationException>(stream.GetStreamUrl);
        await Assert.ThrowsAsync<InvalidOperationException>(stream.GetChatUrl);
    }

    [Fact]
    public async Task RecoverAMissingLocalizedLoginByChannelIdAndRetainIt()
    {
        var stream = CreateStream("한동숙");
        var users = new List<User> { new() { Id = ChannelId, Login = "current_login", DisplayName = "Current_Login" } };
        client.GetUsers(Arg.Is<GetUsersQuery>(query => query.UserIds.Contains(ChannelId)), Arg.Any<CancellationToken>()).Returns(users);

        Assert.Equal("https://www.twitch.tv/current_login/", await stream.GetStreamUrl());
        Assert.Equal("https://www.twitch.tv/current_login/chat?popout=true", await stream.GetChatUrl());
        Assert.Equal("current_login", stream.ChannelIdentifier.TwitchLogin);

        var restoredStream = CreateStream("한동숙");
        Assert.Equal("https://www.twitch.tv/current_login/", await restoredStream.GetStreamUrl());
        Assert.Equal("current_login", restoredStream.ChannelIdentifier.TwitchLogin);
        await client.Received(1).GetUsers(Arg.Any<GetUsersQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RetainTheLoginLearnedFromAddingImportingAndTopStreams()
    {
        var users = new List<User> { new() { Id = ChannelId, Login = "known_login", DisplayName = "한동숙" } };
        client.GetUsers(Arg.Any<GetUsersQuery>(), Arg.Any<CancellationToken>()).Returns(users);
        client.GetStreams(Arg.Any<GetStreamsQuery>(), Arg.Any<CancellationToken>()).Returns(new StreamsRoot { Streams = [] });

        var result = Assert.Single(await sut.AddChannel(new ChannelIdentifier(sut, ChannelId)));
        client.ClearReceivedCalls();

        Assert.Equal("https://www.twitch.tv/known_login/", await result.LivestreamModel.GetStreamUrl());
        Assert.Equal("known_login", result.ChannelIdentifier.TwitchLogin);

        // An imported follow list supplies the login of each channel.
        client.GetUserByUsername("importer", Arg.Any<CancellationToken>())
            .Returns(new User { Id = "importer-id", Login = "importer", DisplayName = "Importer" });
        List<FollowedChannel> follows = [new() { BroadcasterId = "67890", BroadcasterLogin = "imported_login", BroadcasterName = "한동숙" }];
        client.GetFollowedChannels("importer-id", Arg.Any<CancellationToken>()).Returns(follows);

        var imported = Assert.Single(await sut.GetFollowedChannels("importer"));

        Assert.Equal("https://www.twitch.tv/imported_login/", await imported.LivestreamModel.GetStreamUrl());
        Assert.Equal("imported_login", imported.ChannelIdentifier.TwitchLogin);

        // So do top streams.
        client.GetStreams(Arg.Any<GetStreamsQuery>(), Arg.Any<CancellationToken>()).Returns(CreateLiveResponse());
        var response = await sut.GetTopStreams(new TopStreamQuery { Take = 1 });
        var top = Assert.Single(response.LivestreamModels);

        Assert.Equal("https://www.twitch.tv/known_login/", await top.GetStreamUrl());
        await client.DidNotReceive().GetUsers(Arg.Any<GetUsersQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UpdateTheKnownLoginFromLivePollingAfterARename()
    {
        var stream = CreateStream("OldName");
        stream.ChannelIdentifier.TwitchLogin = "oldname";
        sut.AddChannelWithoutQuerying(stream.ChannelIdentifier);
        client.GetStreams(Arg.Any<GetStreamsQuery>(), Arg.Any<CancellationToken>()).Returns(CreateLiveResponse());

        await sut.QueryChannels(CancellationToken.None);

        Assert.Equal("https://www.twitch.tv/known_login/", await stream.GetStreamUrl());
        Assert.Equal("한동숙", stream.ChannelIdentifier.DisplayName);
        await client.DidNotReceive().GetUsers(Arg.Any<GetUsersQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UseTheNewestTopStreamsCursorWhenTheSamePageLoadsOutOfOrder()
    {
        const string CurrentCursor = "current";
        const string Language = "de";
        var oldResponse = new TaskCompletionSource<StreamsRoot>();
        var currentResponse = new StreamsRoot { Streams = [], Pagination = new() { Cursor = CurrentCursor } };
        client.GetStreams(Arg.Any<GetStreamsQuery>(), Arg.Any<CancellationToken>())
            .Returns(oldResponse.Task, Task.FromResult(currentResponse));

        var oldRequest = sut.GetTopStreams(new TopStreamQuery { Take = 1, Languages = [Language, "fr"] });
        await sut.GetTopStreams(new TopStreamQuery { Take = 1, Languages = [Language, "fr"] });
        oldResponse.SetResult(new StreamsRoot { Streams = [], Pagination = new() { Cursor = "old" } });
        await oldRequest;

        await sut.GetTopStreams(new TopStreamQuery { Skip = 1, Take = 1, Languages = [Language, "fr"] });
        await sut.GetTopStreams(new TopStreamQuery { Skip = 1, Take = 1 });

        await client.Received(1).GetStreams(
            Arg.Is<GetStreamsQuery>(query => query.Pagination.After == CurrentCursor && query.Languages.Contains(Language)),
            Arg.Any<CancellationToken>());
        await client.Received(1).GetStreams(
            Arg.Is<GetStreamsQuery>(query => query.Pagination.After == null && query.Languages.Count == 0),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UseTheNewestVodCursorKeepTheClipWindowAcrossPagesAndLendTheLiveThumbnailOnlyToTheRunningVod()
    {
        const string Channel = "channel";
        const string CurrentCursor = "current";
        client.GetUserByUsername(Channel, Arg.Any<CancellationToken>()).Returns(new User { Id = ChannelId });
        var oldResponse = new TaskCompletionSource<VideosRoot>();
        var currentResponse = new VideosRoot { Videos = [], Pagination = new() { Cursor = CurrentCursor } };
        client.GetVideos(Arg.Any<GetVideosQuery>(), Arg.Any<CancellationToken>())
            .Returns(oldResponse.Task, Task.FromResult(currentResponse));

        var oldRequest = sut.GetVods(new VodQuery { StreamDisplayName = Channel, Take = 1 });
        await sut.GetVods(new VodQuery { StreamDisplayName = Channel, Take = 1 });
        oldResponse.SetResult(new VideosRoot { Videos = [], Pagination = new() });
        await oldRequest;

        await sut.GetVods(new VodQuery { StreamDisplayName = Channel, Skip = 1, Take = 1 });

        await client.Received(1).GetVideos(
            Arg.Is<GetVideosQuery>(query => query.CursorPagination.After == CurrentCursor),
            Arg.Any<CancellationToken>());

        // A clip page requests the first page's creation window, which shifts with the clock.
        var clip = new Clip { Url = "https://clips.twitch.tv/slug", Title = "a\nclip", Duration = 12.5 };
        var clipQueries = new List<GetClipsQuery>();
        client.GetClips(Arg.Do<GetClipsQuery>(clipQueries.Add), Arg.Any<CancellationToken>())
            .Returns(new ClipsRoot { Clips = [clip], Pagination = new() { Cursor = CurrentCursor } });

        const int Days = 7;
        var firstClipPage = new VodQuery { StreamDisplayName = Channel, Take = 1, VodTypes = ["Clips"], CreatedWithinDays = Days };
        var firstClips = await sut.GetVods(firstClipPage);
        await Task.Delay(TimeSpan.FromMilliseconds(1));
        await sut.GetVods(new VodQuery { StreamDisplayName = Channel, Skip = 1, Take = 1, VodTypes = ["Clips"], CreatedWithinDays = Days });

        var firstClip = Assert.Single(firstClips.Vods);
        Assert.True(firstClips.HasNextPage);
        Assert.Equal(clip.Url, firstClip.Url);
        Assert.Equal("a clip", firstClip.Title);
        Assert.Equal(TimeSpan.FromSeconds(clip.Duration), firstClip.Length);
        Assert.Equal(2, clipQueries.Count);
        Assert.Equal(CurrentCursor, clipQueries[1].CursorPagination.After);
        Assert.NotNull(clipQueries[0].StartedAt);
        Assert.Equal(clipQueries[0].StartedAt, clipQueries[1].StartedAt);
        Assert.Equal(clipQueries[0].StartedAt?.AddDays(Days), clipQueries[1].EndedAt);

        // After a restart, the previous stream's VOD can still be processing; only the running stream's VOD is live and borrows the live thumbnail.
        const string Processing = "https://example.test/404_processing_%{width}x%{height}.png";
        var videos = new VideosRoot { Videos = [CreateVideo("running", Processing), CreateVideo("previous", Processing)], Pagination = new() };
        var running = new Stream { Id = "running", ThumbnailTemplateUrl = "https://example.test/live-{width}x{height}.jpg" };
        client.GetVideos(Arg.Any<GetVideosQuery>(), Arg.Any<CancellationToken>()).Returns(videos);
        client.GetStreams(Arg.Any<GetStreamsQuery>(), Arg.Any<CancellationToken>()).Returns(new StreamsRoot { Streams = [running] });

        var vods = (await sut.GetVods(new VodQuery { StreamDisplayName = Channel, Take = 2 })).Vods;

        Assert.Equal([true, false], vods.Select(vod => vod.IsLive));
        string[] thumbnails = ["https://example.test/live-640x360.jpg", "https://example.test/404_processing_640x360.png"];
        Assert.Equal(thumbnails, vods.Select(vod => vod.PreviewImage));
    }

    private static Video CreateVideo(string streamId, string thumbnailTemplateUrl) => new()
    {
        StreamId = streamId,
        Url = "https://www.twitch.tv/videos/" + streamId,
        Title = streamId,
        Description = "",
        Duration = "1h0m0s",
        ThumbnailTemplateUrl = thumbnailTemplateUrl,
    };

    private static StreamsRoot CreateLiveResponse() => new()
    {
        Streams =
        [
            new Stream
            {
                UserId = ChannelId,
                UserLogin = "known_login",
                UserName = "한동숙",
                ThumbnailTemplateUrl = "https://example.test/{width}x{height}.jpg",
                Type = "live",
            },
        ],
    };

    private LivestreamModel CreateStream(string displayName)
    {
        var channel = new ChannelIdentifier(sut, ChannelId) { DisplayName = displayName };
        return new LivestreamModel(ChannelId, channel);
    }
}
