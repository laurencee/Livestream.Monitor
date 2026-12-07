using System;
using System.IO;
using System.Threading.Tasks;
using ExternalAPIs.Kick;
using ExternalAPIs.Kick.Query;
using Xunit;

namespace ExternalAPIs.Tests;

[Trait("Category", "LiveApi")]
public class KickClientShould
{
    private const int Dota2CategoryId = 14;
    private const string TestSlug = "gmhikaru";
    private const string TestSlug2 = "xqc";
    private const int TestBroadcastUserId = 1820952; // gmhikaru
    private const int TestBroadcastUserId2 = 676; // xqc

    private readonly KickReadonlyClient sut = new();

    public KickClientShould()
    {
        // Create this file locally. The test project already copies it to the output folder.
        var twitchAccessToken = File.ReadAllText("kickaccesstoken.local");
        sut.SetAccessToken(twitchAccessToken);
    }

    [Fact]
    public async Task GetChannelBySlug()
    {
        var query = new GetChannelsQuery
        {
            Slugs = [TestSlug, TestSlug2],
        };
        var channelsRoot = await sut.GetChannels(query);

        Assert.NotNull(channelsRoot);
        Assert.Equal(query.Slugs.Count, channelsRoot.Data.Count);
        Assert.Equal(TestSlug, channelsRoot.Data[0].Slug, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(TestSlug2, channelsRoot.Data[1].Slug, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetChannelById()
    {
        var query = new GetChannelsQuery
        {
            BroadcasterUserIds = [TestBroadcastUserId, TestBroadcastUserId2],
        };
        var channelsRoot = await sut.GetChannels(query);

        Assert.NotNull(channelsRoot);
        Assert.Equal(query.BroadcasterUserIds.Count, channelsRoot.Data.Count);
        Assert.Equal(TestBroadcastUserId, channelsRoot.Data[0].BroadcasterUserId);
        Assert.Equal(TestBroadcastUserId2, channelsRoot.Data[1].BroadcasterUserId);
    }

    [InlineData(Dota2CategoryId)]
    [InlineData(null)]
    [Theory]
    public async Task GetTopStreams(int? categoryId)
    {
        if (categoryId.HasValue)
        {
            var categories = await sut.GetCategories("Dota");
            Assert.Contains(categories, category => category.Name == "Dota 2" && category.Id == categoryId);
        }
        else
        {
            var languages = await sut.GetStreamLanguages();
            Assert.Contains(languages, language => language.Code == "en" && language.Name == "English");
        }

        const string Language = "en";
        var query = new GetLivestreamsQuery()
        {
            CategoryId = categoryId,
            Language = categoryId.HasValue ? null : Language,
            Sort = LivestreamsSort.ViewerCount,
        };
        var livestreamsRoot = await sut.GetLivestreams(query);

        Assert.NotNull(livestreamsRoot);
        // The endpoint only returns data for online streams, and an OK response doesn't mean the request was correct.
        Assert.Equal("OK", livestreamsRoot.Message, StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(livestreamsRoot.Data);
        if (categoryId.HasValue) Assert.All(livestreamsRoot.Data, stream => Assert.Equal(categoryId.Value, stream.Category.Id));
        else Assert.All(livestreamsRoot.Data, stream => Assert.Equal(Language, stream.Language));
    }

    [Fact]
    public async Task GetLaterTopStreamsPages()
    {
        var page2 = await sut.GetLivestreams(new GetLivestreamsQuery { Sort = LivestreamsSort.ViewerCount, Page = 2 });
        var page3 = await sut.GetLivestreams(new GetLivestreamsQuery { Sort = LivestreamsSort.ViewerCount, Page = 3 });

        // The endpoint only returns data for online streams, and an OK response doesn't mean the request was correct.
        Assert.Equal("OK", page2.Message, StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(page2.Data);
        Assert.Equal("OK", page3.Message, StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(page3.Data);
    }
}
