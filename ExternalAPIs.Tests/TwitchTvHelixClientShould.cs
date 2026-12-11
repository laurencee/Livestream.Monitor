using System;
using ExternalAPIs.TwitchTv.Helix;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ExternalAPIs.TwitchTv.Helix.Query;
using Xunit;

namespace ExternalAPIs.Tests
{
    [Trait("Category", "LiveApi")]
    public class TwitchTvHelixClientShould
    {
        private const string JustChattingGameId = "509658";
        private const string UserIdThijs = "57025612";

        private readonly TwitchTvHelixHelixReadonlyClient sut = new();

        public TwitchTvHelixClientShould()
        {
            // Create this file locally. The test project already copies it to the output folder.
            var twitchAccessToken = File.ReadAllText("twitchaccesstoken.local");
            sut.SetAccessToken(twitchAccessToken);
        }

        [Fact]
        public async Task GetUser()
        {
            string expectedUser = "thijs";
            var query = new GetUsersQuery();
            query.UserNames.Add(expectedUser);
            var users = await sut.GetUsers(query);

            Assert.NotNull(users);
            Assert.NotEmpty(users);
            Assert.Equal(expectedUser, users[0].DisplayName, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task GetTopGamesList()
        {
            var topGames = await sut.GetTopGames();
            Assert.NotNull(topGames);
            Assert.NotEmpty(topGames);

            topGames.ForEach(x =>
            {
                Assert.NotNull(x.Id);
                Assert.NotNull(x.Name);
            });
        }

        [Fact]
        public async Task FindGamesByName()
        {
            const string ExpectedGameName = "World of Warcraft";
            const string NameWithAmpersand = "Dungeons & Dragons";
            var query = new GetGamesQuery { GameNames = [ExpectedGameName, NameWithAmpersand] };
            var gamesResult = await sut.GetGames(query);
            Assert.Contains(gamesResult, game => game.Name == ExpectedGameName);
            Assert.Contains(gamesResult, game => game.Name == NameWithAmpersand);
        }

        [Fact]
        public async Task GetTopGameStreams()
        {
            const string Language = "en";
            var topStreamsQuery = new GetStreamsQuery()
            {
                GameIds = [JustChattingGameId],
                Languages = [Language],
            };
            var topStreams = await sut.GetStreams(topStreamsQuery);
            Assert.NotNull(topStreams);
            Assert.NotEmpty(topStreams.Streams);

            Assert.All(topStreams.Streams, stream => Assert.Equal(JustChattingGameId, stream.GameId));
            Assert.All(topStreams.Streams, stream => Assert.Equal(Language, stream.Language));
        }

        [Fact]
        public async Task GetChannelVideosAndClips()
        {
            var channelVideosQuery = new GetVideosQuery()
            {
                UserId = UserIdThijs,
            };
            var channelVideos = await sut.GetVideos(channelVideosQuery);
            Assert.NotNull(channelVideos);
            Assert.NotEmpty(channelVideos.Videos);

            // Helix sorts highlights by views, but not past broadcasts.
            var popularQuery = new GetVideosQuery { UserId = UserIdThijs, Type = "highlight", Sort = "views", First = 5 };
            var popularVideos = await sut.GetVideos(popularQuery);
            var viewCounts = popularVideos.Videos.Select(video => video.ViewCount).ToList();
            Assert.NotEmpty(viewCounts);
            Assert.Equal(viewCounts.OrderDescending(), viewCounts);

            // A past window keeps the result stable; clips stay until their broadcaster deletes them.
            var windowStart = new DateTimeOffset(year: 2025, month: 1, day: 6, hour: 0, minute: 0, second: 0, offset: TimeSpan.Zero);
            var windowEnd = windowStart.AddDays(3);
            var clipsQuery = new GetClipsQuery { BroadcasterId = UserIdThijs, StartedAt = windowStart, EndedAt = windowEnd, First = 2 };
            var clips = await sut.GetClips(clipsQuery);
            Assert.Equal(2, clips.Clips.Count);
            Assert.NotNull(clips.Pagination.Cursor);
            Assert.All(clips.Clips, clip =>
            {
                Assert.StartsWith("https://", clip.Url);
                Assert.True(clip.Duration > 0);
                Assert.InRange(clip.CreatedAt, windowStart, windowEnd);
            });
        }
        
        [Fact]
        public async Task SearchCategories()
        {
            var twitchCategories = await sut.SearchCategories("Just Chatting");
            Assert.NotNull(twitchCategories);
            Assert.NotEmpty(twitchCategories);
        }
    }
}
