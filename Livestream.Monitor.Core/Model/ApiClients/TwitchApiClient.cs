using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ExternalAPIs;
using ExternalAPIs.TwitchTv.Helix;
using ExternalAPIs.TwitchTv.Helix.Dto;
using ExternalAPIs.TwitchTv.Helix.Query;
using Livestream.Monitor.Core;
using Livestream.Monitor.Core.Settings;
using Livestream.Monitor.Model.Monitoring;
using RequestConstants = ExternalAPIs.TwitchTv.Helix.RequestConstants;

namespace Livestream.Monitor.Model.ApiClients
{
    public class TwitchApiClient(
        ITwitchTvHelixReadonlyClient twitchTvHelixClient,
        ISettingsHandler settingsHandler)
        : IApiClient
    {
        public const string API_NAME = "twitchtv";

        // The VOD types users choose from and the Helix video type each requests; clips come from their own endpoint
        // and are always most viewed first. Helix returns past broadcasts out of view order when sorted by views:
        // https://github.com/twitchdev/issues/issues/1027
        private const string ClipsVodType = "Clips";
        private static readonly (string VodType, string HelixType, bool SortsByViews)[] VodTypeChoices =
        [
            ("VODs", "archive", false),
            (ClipsVodType, null, false),
            ("Highlights", "highlight", true),
            ("Uploads", "upload", true),
        ];

        private const string RedirectUri = @"https://github.com/laurencee/Livestream.Monitor";
        private const string BaseUrl = @"https://www.twitch.tv/";

        private readonly ITwitchTvHelixReadonlyClient twitchTvHelixClient = twitchTvHelixClient ?? throw new ArgumentNullException(nameof(twitchTvHelixClient));
        private readonly ISettingsHandler settingsHandler = settingsHandler ?? throw new ArgumentNullException(nameof(settingsHandler));
        private readonly HashSet<ChannelIdentifier> monitoredChannels = [];
        private readonly Dictionary<string, string> gameNameToIdMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, User> streamDisplayNameToUserMap = new();
        private readonly ConcurrentDictionary<TopStreamQuery, NextPage> topStreamsPaginationKeyMap = new();
        private readonly ConcurrentDictionary<VodQuery, NextPage> vodsPaginationKeyMap = new();
        private long paginationRequestId;

        public string ApiName => API_NAME;

        public bool HasChatSupport => true;

        public bool HasVodViewerSupport => true;

        public bool HasTopStreamsSupport => true;

        public bool HasTopStreamGameFilterSupport => true;

        public bool HasFollowedChannelsQuerySupport => true;

        public bool IsAuthorized => settingsHandler.Settings.Twitch.IsAuthTokenSet || settingsHandler.Settings.Twitch.PassthroughClientId;
        public bool CanAuthorizeWithoutUserInput => false;
        public bool HasQuickQuerySupport => false;

        public List<string> VodTypes { get; } = [.. VodTypeChoices.Select(choice => choice.VodType)];

        public bool HasVodAgeFilter(string vodType) => vodType.IsEqualTo(ClipsVodType);

        public bool HasVodSortOrder(string vodType) => FindVodTypeChoice(vodType).SortsByViews;

        // A loop, since the toolbar asks every frame and a capturing lambda would allocate.
        private static (string VodType, string HelixType, bool SortsByViews) FindVodTypeChoice(string vodType)
        {
            foreach (var choice in VodTypeChoices)
                if (choice.VodType.IsEqualTo(vodType))
                    return choice;

            return default;
        }

        public async Task Authorize(IUserDialogs screen)
        {
            var authorize = await screen.Confirm("Twitch Authorization",
                "Twitch requires authorization for querying livestreams.\nWould you like to authorize this application now?",
                affirmative: "Yes",
                negative: "No");
            if (!authorize) return;

            RequestAuthorization();

            var input = await screen.Prompt(title: "Authorization Token",
                message:
                "Once you've approved me, please copy the full redirect url to here so we can save your access token for future use." +
                Environment.NewLine +
                Environment.NewLine +
                $"*Note* The url should start with '{RedirectUri}'");

            if (string.IsNullOrWhiteSpace(input))
            {
                await screen.ShowMessage("Authorization cancelled", "Authorization process was cancelled.");
                return;
            }

            if (input.StartsWith(RedirectUri))
            {
                var match = Regex.Match(input, "#access_token=(?<token>.*?)&");
                if (match.Groups["token"].Success)
                {
                    settingsHandler.Settings.Twitch.AuthToken = match.Groups["token"].Value;
                    settingsHandler.SaveSettings();
                    twitchTvHelixClient.SetAccessToken(settingsHandler.Settings.Twitch.AuthToken);
                    await Initialize();
                    return;
                }
            }

            await screen.ShowMessage("Bad url provided",
                $"Please make sure you copy the full url, it should start with '{RedirectUri}'");
        }

        public async Task<string> FindChannelIconUrl(ChannelIdentifier channel, CancellationToken cancellationToken)
        {
            var query = new GetUsersQuery { UserIds = [channel.ChannelId] };
            var users = await twitchTvHelixClient.GetUsers(query, cancellationToken);
            return users.FirstOrDefault()?.ProfileImageUrl?.ToString();
        }

        public async Task<string> GetStreamUrl(LivestreamModel livestreamModel)
        {
            if (livestreamModel == null) throw new ArgumentNullException(nameof(livestreamModel));

            var urlSuffix = await GetStreamUrlSuffix(livestreamModel.ChannelIdentifier);
            return $"{BaseUrl}{urlSuffix}/";
        }

        public async Task<string> GetChatUrl(LivestreamModel livestreamModel)
        {
            if (livestreamModel == null) throw new ArgumentNullException(nameof(livestreamModel));

            var urlSuffix = await GetStreamUrlSuffix(livestreamModel.ChannelIdentifier);
            return $"{BaseUrl}{urlSuffix}/chat?popout=true";
        }

        public async Task<List<LivestreamQueryResult>> AddChannel(ChannelIdentifier newChannel)
        {
            if (newChannel == null) throw new ArgumentNullException(nameof(newChannel));

            // shorter implementation of QueryChannels
            var queryResults = new List<LivestreamQueryResult>();
            User user;
            if (long.TryParse(newChannel.ChannelId, out _))
            {
                var users = await twitchTvHelixClient.GetUsers(new GetUsersQuery() { UserIds = [newChannel.ChannelId] });
                user = users.FirstOrDefault();
            }
            else
            {
                user = await FindUser(newChannel.ChannelId);
            }

            if (user == null) throw new InvalidOperationException("No user found for id " + newChannel.ChannelId);

            newChannel.OverrideChannelId(user.Id);
            newChannel.DisplayName = user.DisplayName;
            newChannel.TwitchLogin = user.Login;
            var livestream = new LivestreamModel(user.Id, newChannel) { DisplayName = user.DisplayName };

            var streamsRoot = await twitchTvHelixClient.GetStreams(new GetStreamsQuery() { UserIds = [user.Id] });
            var onlineStream = streamsRoot.Streams.FirstOrDefault();
            if (onlineStream != null)
            {
                ApplyStreamDetails(livestream, onlineStream);
            }

            queryResults.Add(new LivestreamQueryResult(newChannel)
            {
                LivestreamModel = livestream
            });

            if (queryResults.All(x => x.IsSuccess))
            {
                monitoredChannels.Add(newChannel);
            }
            return queryResults;
        }

        public void AddChannelWithoutQuerying(ChannelIdentifier newChannel)
        {
            if (newChannel == null) throw new ArgumentNullException(nameof(newChannel));
            monitoredChannels.Add(newChannel);
        }

        public Task RemoveChannel(ChannelIdentifier channelIdentifier)
        {
            monitoredChannels.Remove(channelIdentifier);
            return Task.CompletedTask;
        }

        public async Task<List<LivestreamQueryResult>> QueryChannels(CancellationToken cancellationToken)
        {
            var queryResults = new List<LivestreamQueryResult>();
            if (monitoredChannels.Count == 0) return queryResults;

            // Twitch's "get streams" call only returns online streams, so a channel missing from the result is treated as
            // offline. Telling whether it still exists would need a separate request for its channel details.
            List<Stream> onlineStreams = [];

            int retryCount = 0;
            bool success = false;
            while (!success && !cancellationToken.IsCancellationRequested && retryCount < 3)
            {
                try
                {
                    var query = new GetStreamsQuery();
                    query.UserIds.AddRange(monitoredChannels.Select(x => x.ChannelId));
                    var streamsRoot = await twitchTvHelixClient.GetStreams(query, cancellationToken);
                    onlineStreams = streamsRoot.Streams;
                    success = true;
                }
                catch (HttpRequestWithStatusException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    await Task.Delay(2000, cancellationToken);
                    retryCount++;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!success)
                throw new HttpRequestWithStatusException(HttpStatusCode.ServiceUnavailable, "Twitch remained unavailable after retries.");

            foreach (var onlineStream in onlineStreams)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var channelIdentifier = monitoredChannels.First(x => x.ChannelId.IsEqualTo(onlineStream.UserId));

                channelIdentifier.DisplayName = onlineStream.UserName;
                channelIdentifier.TwitchLogin = onlineStream.UserLogin;
                var livestream = new LivestreamModel(onlineStream.UserId, channelIdentifier);
                ApplyStreamDetails(livestream, onlineStream);
                queryResults.Add(new LivestreamQueryResult(channelIdentifier)
                {
                    LivestreamModel = livestream
                });
            }

            var offlineStreams = monitoredChannels.Where(x => onlineStreams.All(y => y.UserId != x.ChannelId)).ToList();
            foreach (var offlineStream in offlineStreams)
            {
                var queryResult = new LivestreamQueryResult(offlineStream)
                {
                    LivestreamModel = new LivestreamModel(offlineStream.ChannelId, offlineStream)
                    {
                        DisplayName = offlineStream.DisplayName ?? offlineStream.ChannelId
                    }
                };

                queryResults.Add(queryResult);
            }

            return queryResults;
        }

        public Task<List<LivestreamQueryResult>> QueryChannelsQuickly(CancellationToken cancellationToken) => QueryChannels(cancellationToken);

        public async Task<VodsResponse> GetVods(VodQuery vodQuery)
        {
            if (vodQuery == null) throw new ArgumentNullException(nameof(vodQuery));
            if (string.IsNullOrWhiteSpace(vodQuery.StreamDisplayName)) throw new ArgumentNullException(nameof(vodQuery.StreamDisplayName));

            var requestId = Interlocked.Increment(ref paginationRequestId);

            var user = await FindUser(vodQuery.StreamDisplayName);
            if (user == null) return new VodsResponse();

            vodsPaginationKeyMap.TryGetValue(vodQuery, out var page);
            var nextPageKeyLookup = new VodQuery()
            {
                StreamDisplayName = vodQuery.StreamDisplayName,
                Skip = vodQuery.Skip + vodQuery.Take,
                Take = vodQuery.Take,
                VodTypes = vodQuery.VodTypes,
                CreatedWithinDays = vodQuery.CreatedWithinDays,
                SortOrder = vodQuery.SortOrder,
            };

            var vodType = vodQuery.VodTypes.FirstOrDefault();
            if (vodType.IsEqualTo(ClipsVodType)) return await GetClips(vodQuery, nextPageKeyLookup, user.Id, page, requestId);

            var choice = FindVodTypeChoice(vodType);

            var getVideosQuery = new GetVideosQuery()
            {
                UserId = user.Id,
                First = vodQuery.Take,
                Type = choice.HelixType,
                Sort = choice.SortsByViews && vodQuery.SortOrder == VodSortOrder.Popular ? "views" : null,
                CursorPagination = new CursorPagination()
                {
                    After = page.Cursor
                }
            };
            var videosRoot = await twitchTvHelixClient.GetVideos(getVideosQuery);
            var nextCursor = videosRoot.Pagination.Cursor;
            RememberNextPage(vodsPaginationKeyMap, nextPageKeyLookup, new NextPage(requestId, nextCursor));

            // While a stream is live, its VOD may still have a placeholder thumbnail. The stream lends it one and marks it live.
            Stream liveStream = null;
            if (videosRoot.Videos.Any(video => IsProcessingVodThumbnail(video.ThumbnailTemplateUrl)))
            {
                var streamsRoot = await twitchTvHelixClient.GetStreams(new GetStreamsQuery()
                {
                    UserIds = [user.Id],
                });
                liveStream = streamsRoot.Streams.FirstOrDefault();
            }

            var vods = videosRoot.Videos.Select(video =>
            {
                var isLive = liveStream != null && video.StreamId == liveStream.Id;
                var thumbnailTemplate = video.ThumbnailTemplateUrl;
                if (isLive && IsProcessingVodThumbnail(thumbnailTemplate) && !string.IsNullOrWhiteSpace(liveStream.ThumbnailTemplateUrl))
                    thumbnailTemplate = liveStream.ThumbnailTemplateUrl;

                // Twitch serves the placeholder of a VOD still processing only at a smaller size than the preview's.
                var previewImage = IsProcessingVodThumbnail(thumbnailTemplate) ? null : ResolveLargeThumbnailUrl(thumbnailTemplate);
                // stupid fucking new duration format from twitch instead of just returning seconds or some other sensible value
                var match = Regex.Match(video.Duration, @"((?<hours>\d+)?h)?((?<mins>\d+)?)m?(?<secs>\d+)s");
                var hours = match.Groups["hours"].Value;
                var mins = match.Groups["mins"].Value;
                var secs = match.Groups["secs"].Value;
                var timespan = new TimeSpan(hours.ToInt(), mins.ToInt(), secs.ToInt());

                return new VodDetails
                {
                    Url = video.Url,
                    Length = timespan,
                    RecordedAt = video.CreatedAt,
                    Description = VodDetails.NormalizeDescription(video.Description),
                    Title = ToSingleLine(video.Title),
                    ViewCount = video.ViewCount,
                    IsLive = isLive,
                    PreviewImage = previewImage,
                    ApiClient = this,
                };
            }).ToList();

            // Helix returns a cursor even after the last video, so a short page is the last.
            var hasNextPage = !string.IsNullOrEmpty(nextCursor) && videosRoot.Videos.Count >= getVideosQuery.First;
            return new VodsResponse { Vods = vods, HasNextPage = hasNextPage };
        }

        private async Task<VodsResponse> GetClips(
            VodQuery vodQuery,
            VodQuery nextPageKeyLookup,
            string broadcasterId,
            NextPage page,
            long requestId)
        {
            var getClipsQuery = new GetClipsQuery
            {
                BroadcasterId = broadcasterId,
                First = vodQuery.Take,
                CursorPagination = new CursorPagination { After = page.Cursor },
            };
            DateTimeOffset? windowStart = null;
            if (vodQuery.CreatedWithinDays is { } days)
            {
                // Later pages reuse the first page's window so the cursor keeps addressing the same result set.
                windowStart = page.ClipWindowStart ?? DateTimeOffset.UtcNow.AddDays(-days);
                getClipsQuery.StartedAt = windowStart;
                getClipsQuery.EndedAt = windowStart.Value.AddDays(days);
            }

            var clipsRoot = await twitchTvHelixClient.GetClips(getClipsQuery);
            var nextCursor = clipsRoot.Pagination.Cursor;
            RememberNextPage(vodsPaginationKeyMap, nextPageKeyLookup, new NextPage(requestId, nextCursor, windowStart));

            var clips = clipsRoot.Clips.Select(clip => new VodDetails
            {
                Url = clip.Url,
                Length = TimeSpan.FromSeconds(clip.Duration),
                RecordedAt = clip.CreatedAt,
                Title = ToSingleLine(clip.Title),
                ViewCount = clip.ViewCount,
                Creator = clip.CreatorName,
                PreviewImage = clip.ThumbnailUrl,
                ApiClient = this,
            }).ToList();
            return new VodsResponse { Vods = clips, HasNextPage = !string.IsNullOrEmpty(nextCursor) };
        }

        private static string ToSingleLine(string text) => text.Replace("\r\n", " ").Replace('\n', ' ').TrimEnd();

        // Helix accepts Twitch's broadcast languages but has no language-list endpoint.
        // https://kawcco.com/twitch-graphql-api/language.doc.html
        public Task<IReadOnlyList<StreamLanguage>> GetStreamLanguages() => BroadcastLanguages.Result;

        private static class BroadcastLanguages
        {
            private const string Codes = "ar asl bg ca cs da de el en es fi fr hi hu id it ja ko ms nl no other pl pt ro ru sk sv th tl tr uk vi zh zh-hk";
            internal static readonly Task<IReadOnlyList<StreamLanguage>> Result = Task.FromResult<IReadOnlyList<StreamLanguage>>(StreamLanguage.FromCodes(Codes));
        }

        public async Task<TopStreamsResponse> GetTopStreams(TopStreamQuery topStreamQuery)
        {
            if (topStreamQuery == null) throw new ArgumentNullException(nameof(topStreamQuery));

            var requestId = Interlocked.Increment(ref paginationRequestId);
            topStreamsPaginationKeyMap.TryGetValue(topStreamQuery, out var page);
            var query = new GetStreamsQuery()
            {
                // Twitch sometimes returns fewer streams than requested, for an unknown reason.
                // Ask for a few more to try to avoid pagination issues.
                First = topStreamQuery.Take + 5,
                Pagination = new CursorPagination()
                {
                    After = page.Cursor,
                },
            };

            query.Languages.AddRange(topStreamQuery.Languages.AsSpan());

            if (!topStreamQuery.GameNames.IsEmpty)
            {
                var missing = topStreamQuery.GameNames.Where(name => !gameNameToIdMap.ContainsKey(name)).ToList();
                if (missing.Count != 0)
                {
                    var games = await twitchTvHelixClient.GetGames(new GetGamesQuery { GameNames = missing });
                    foreach (var game in games) gameNameToIdMap[game.Name] = game.Id;
                }

                foreach (var name in topStreamQuery.GameNames)
                    if (gameNameToIdMap.TryGetValue(name, out var id))
                        query.GameIds.Add(id);

                if (query.GameIds.Count == 0) return new TopStreamsResponse();
            }

            var topStreams = await twitchTvHelixClient.GetStreams(query);
            var nextPageKeyLookup = new TopStreamQuery()
            {
                GameNames = topStreamQuery.GameNames,
                Languages = topStreamQuery.Languages,
                Skip = topStreamQuery.Skip + topStreamQuery.Take,
                Take = topStreamQuery.Take,
            };
            RememberNextPage(topStreamsPaginationKeyMap, nextPageKeyLookup, new NextPage(requestId, topStreams.Pagination?.Cursor));

            var livestreamModels = new List<LivestreamModel>();
            foreach (var stream in topStreams.Streams.Take(topStreamQuery.Take))
            {
                var channelIdentifier = new ChannelIdentifier(this, stream.UserId)
                {
                    DisplayName = stream.UserName,
                    TwitchLogin = stream.UserLogin,
                };
                var livestreamModel = new LivestreamModel(stream.UserId, channelIdentifier);
                ApplyStreamDetails(livestreamModel, stream);

                livestreamModels.Add(livestreamModel);
            }

            return new TopStreamsResponse()
            {
                LivestreamModels = livestreamModels,
                HasNextPage = topStreams.Pagination?.Cursor != null,
            };
        }

        public async Task<List<string>> GetKnownGameNames(string filterGameName)
        {
            if (string.IsNullOrEmpty(filterGameName))
            {
                var topGames = await twitchTvHelixClient.GetTopGames();
                foreach (var game in topGames) gameNameToIdMap[game.Name] = game.Id;

                return topGames.Select(game => game.Name).ToList();
            }

            var twitchGames = await twitchTvHelixClient.SearchCategories(filterGameName);
            if (twitchGames == null) return [];

            foreach (var game in twitchGames) gameNameToIdMap[game.Name] = game.Id;

            return twitchGames.Select(game => game.Name).ToList();
        }

        public async Task<List<LivestreamQueryResult>> GetFollowedChannels(string userName)
        {
            var user = await FindUser(userName);
            if (user == null) throw new InvalidOperationException("Could not find user with username: " + userName);

            streamDisplayNameToUserMap[user.DisplayName] = user;
            var userFollows = await twitchTvHelixClient.GetFollowedChannels(user.Id);
            return (from follow in userFollows
                    let channelIdentifier = new ChannelIdentifier(this, follow.BroadcasterId)
                    {
                        DisplayName = follow.BroadcasterName,
                        TwitchLogin = follow.BroadcasterLogin,
                    }
                    select new LivestreamQueryResult(channelIdentifier)
                    {
                        LivestreamModel = new LivestreamModel(follow.BroadcasterId, channelIdentifier)
                        {
                            DisplayName = follow.BroadcasterName,
                        }
                    }).ToList();
        }

        public Task<InitializeApiClientResult> Initialize(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            twitchTvHelixClient.SetAccessToken(settingsHandler.Settings.Twitch.AuthToken);
            // User details are loaded on demand by GetStreamUrlSuffix/FindUser;
            // the saved display names are enough to start querying live streams.
            return Task.FromResult(new InitializeApiClientResult());
        }

        private async Task<string> GetStreamUrlSuffix(ChannelIdentifier channel)
        {
            if (!string.IsNullOrEmpty(channel.TwitchLogin)) return channel.TwitchLogin;

            // An ordinary display name differs from the login only in case, so lower-casing it recovers a missing login.
            // A localized display name cannot recover it, so look the user up instead.
            // https://help.twitch.tv/s/article/display-names-on-twitch
            var displayName = channel.DisplayName;
            if (!string.IsNullOrEmpty(displayName) && Regex.IsMatch(displayName, @"\A[A-Za-z0-9_]+\z"))
                return displayName.ToLowerInvariant();

            var user = await FindUser(channel);
            if (user == null)
                throw new InvalidOperationException($"Channel {channel.DisplayName} does not exist (likely suspended or deleted)");

            channel.TwitchLogin = user.Login;
            return user.Login;
        }

        private static void ApplyStreamDetails(
            LivestreamModel livestreamModel,
            Stream stream)
        {
            // Helix includes the category name; no separate game lookup is needed.
            // https://dev.twitch.tv/docs/api/reference/#get-streams
            livestreamModel.Game = stream.GameName;
            livestreamModel.GameId = stream.GameId;
            livestreamModel.Viewers = stream.ViewerCount;

            // The preview stays sharp up to 200% display scaling, and the notification image up to 300%.
            var largeThumbnail = stream.ThumbnailTemplateUrl.Replace("{width}", "1280").Replace("{height}", "720");
            var smallThumbnail = stream.ThumbnailTemplateUrl.Replace("{width}", "320").Replace("{height}", "180");
            livestreamModel.ThumbnailUrls = new ThumbnailUrls
            {
                Large = largeThumbnail,
                Small = smallThumbnail,
            };

            livestreamModel.StartTime = stream.StartedAt;

            // need to update other details before flipping the stream to online
            livestreamModel.Live = stream.Type == "live";

            livestreamModel.DisplayName = stream.UserName;
            livestreamModel.Description = stream.Title;
            livestreamModel.BroadcasterLanguage = stream.Language;
        }

        /// <summary> Launches browser for user to authorize us </summary>
        private void RequestAuthorization()
        {
            const string Scopes = "user:read:follows";

            var request =
                "https://id.twitch.tv/oauth2/authorize?response_type=token" +
                $"&client_id={RequestConstants.ClientIdHeaderValue}" +
                $"&redirect_uri={RedirectUri}" +
                $"&scope={Scopes}";

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(request) { UseShellExecute = true });
        }

        private async Task<User> FindUser(string name)
        {
            // Saved display names may be localized or renamed; resolve monitored channels by ID.
            var channel = monitoredChannels.FirstOrDefault(x => x.ChannelId == name || x.DisplayName.IsEqualTo(name));
            if (channel != null) return await FindUser(channel);
            if (streamDisplayNameToUserMap.TryGetValue(name, out var cachedUser)) return cachedUser;

            var user = await twitchTvHelixClient.GetUserByUsername(name);
            if (user != null) streamDisplayNameToUserMap[name] = user;
            return user;
        }

        private async Task<User> FindUser(ChannelIdentifier channel)
        {
            var cacheKey = channel.DisplayName ?? channel.ChannelId;
            if (streamDisplayNameToUserMap.TryGetValue(cacheKey, out var cachedUser) && cachedUser.Id == channel.ChannelId)
                return cachedUser;

            var query = new GetUsersQuery { UserIds = [channel.ChannelId] };
            var users = await twitchTvHelixClient.GetUsers(query);
            var user = users.FirstOrDefault();
            if (user == null) return null;

            // Also keep the entry under the saved name, so VOD pagination already open under that name keeps working.
            streamDisplayNameToUserMap[cacheKey] = user;
            streamDisplayNameToUserMap[user.DisplayName] = user;
            channel.DisplayName = user.DisplayName;
            channel.TwitchLogin = user.Login;
            return user;
        }

        /// <summary>A page's cursor and the clip window its query repeats, from the request that loaded the page before it.</summary>
        private readonly record struct NextPage(long RequestId, string Cursor, DateTimeOffset? ClipWindowStart = null);

        private static void RememberNextPage<TQuery>(ConcurrentDictionary<TQuery, NextPage> cache, TQuery nextPageQuery, NextPage nextPage)
            where TQuery : PagedQuery
        {
            // A slow response must not replace the cursor from a newer request for the same page.
            cache.AddOrUpdate(
                key: nextPageQuery,
                addValueFactory: static (_, current) => current,
                updateValueFactory: static (_, previous, current) => current.RequestId > previous.RequestId ? current : previous,
                factoryArgument: nextPage);
        }

        private static bool IsProcessingVodThumbnail(string thumbnailTemplateUrl)
        {
            if (string.IsNullOrWhiteSpace(thumbnailTemplateUrl)) return false;
            return thumbnailTemplateUrl.IndexOf("404_processing_", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ResolveLargeThumbnailUrl(string thumbnailTemplateUrl)
        {
            if (string.IsNullOrWhiteSpace(thumbnailTemplateUrl)) return null;

            return thumbnailTemplateUrl
                .Replace("%{width}", "640")
                .Replace("%{height}", "360")
                .Replace("{width}", "640")
                .Replace("{height}", "360");
        }
    }
}
