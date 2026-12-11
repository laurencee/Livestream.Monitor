using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ExternalAPIs;
using ExternalAPIs.Kick;
using ExternalAPIs.Kick.Dto;
using ExternalAPIs.Kick.Query;
using Livestream.Monitor.Core;
using Livestream.Monitor.Model.Monitoring;

namespace Livestream.Monitor.Model.ApiClients;

public class KickApiClient : IApiClient
{
    public const string API_NAME = "kick";

    private const string BaseUrl = @"https://www.kick.com/";

    private readonly IKickReadonlyClient client;
    private readonly ICacheHandler cacheHandler;
    private readonly Func<Task<AuthResponse>> requestAccessToken;
    private readonly HashSet<ChannelIdentifier> monitoredChannels = [];
    private readonly ConcurrentDictionary<string, int> categoryIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim languageRefresh = new(1);
    private DateTimeOffset retryLanguagesAfter;

    public KickApiClient(IKickReadonlyClient client, ICacheHandler cacheHandler)
        : this(client, cacheHandler, RequestAccessToken)
    {
    }

    internal KickApiClient(IKickReadonlyClient client, ICacheHandler cacheHandler, Func<Task<AuthResponse>> requestAccessToken)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
        this.cacheHandler = cacheHandler ?? throw new ArgumentNullException(nameof(cacheHandler));
        this.requestAccessToken = requestAccessToken ?? throw new ArgumentNullException(nameof(requestAccessToken));
    }

    public string ApiName => "kick";
    public bool HasChatSupport => true;
    public bool HasVodViewerSupport => false;
    public bool HasTopStreamsSupport => true;
    public bool HasTopStreamGameFilterSupport => true;
    public bool HasFollowedChannelsQuerySupport => false;
    public bool IsAuthorized { get; private set; }
    public bool CanAuthorizeWithoutUserInput => true;
    public bool HasQuickQuerySupport => false;
    public List<string> VodTypes { get; } = [];

    public bool HasVodAgeFilter(string vodType) => false;

    public bool HasVodSortOrder(string vodType) => false;

    public async Task Authorize(IUserDialogs screen)
    {
        /*
https://docs.kick.com/getting-started/generating-tokens-oauth2-flow#authorization-endpoint

GET
https://id.kick.com/oauth/authorize?
    response_type=code&
    client_id=<your_client_id>&
    redirect_uri=<https://yourapp.com/callback>&
    scope=<scopes>&
    code_challenge=<code_challenge>&
    code_challenge_method=S256&
    state=<random_value>

NOTE: code_challenge is a base64 encoded SHA256 hash of a 43-128 character string (allows A-Z, a-z, 0-9, "-._~")

    returns
    https://yourapp.com/callback?code=<code>&state=random-state
---

https://docs.kick.com/getting-started/generating-tokens-oauth2-flow#token-endpoint

POST
https://id.kick.com/oauth/token

Headers:
Content-Type: application/x-www-form-urlencoded

Body:
{
    grant_type=authorization_code
    client_id=<client_id>
    client_secret=<client_secret>
    redirect_uri=<redirect_uri>
    code_verifier=<code_verifier>
    code=<CODE>
}

ISSUE: this currently requires client secret so it's basically pointless for us to do
the only advantage would be if we could get the user's followed channels but there's no such api for that that atm
so we might as well just do machine-to-machine auth
         */

        if (IsAuthorized) return;

        // Reuse the saved token until shortly before it expires.
        var renewalMargin = TimeSpan.FromDays(1);
        var saved = cacheHandler.Cache.KickAppAccessToken;
        if (!string.IsNullOrWhiteSpace(saved?.Token) && saved.ExpiresAt > DateTimeOffset.UtcNow + renewalMargin)
        {
            client.SetAccessToken(saved.Token);
            IsAuthorized = true;
            return;
        }

        await RenewAccessToken();
    }

    private async Task RenewAccessToken()
    {
        var authResponse = await requestAccessToken();
        if (string.IsNullOrWhiteSpace(authResponse?.AccessToken)) throw new InvalidDataException("Kick returned no app access token.");

        client.SetAccessToken(authResponse.AccessToken);
        IsAuthorized = true;

        var token = new KickAppAccessToken(authResponse.AccessToken, DateTimeOffset.UtcNow.AddSeconds(authResponse.ExpiresIn));
        cacheHandler.Update(cache => cache with { KickAppAccessToken = token });
    }

    private static async Task<AuthResponse> RequestAccessToken()
    {
        var requestUri = "https://id.kick.com/oauth/token";
        byte[] data = Convert.FromBase64String("N2MzNDQyMWYzNTc2N2M5OWM3YzEyMjdlY2NjODRiYzgyNmYwYWNhNjBkMzkyNDFhZTYxZmJhZjIwYjMwNjdiNg==");
        string decodedString = Encoding.UTF8.GetString(data);
        var formData = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "grant_type", "client_credentials" },
            { "client_id", RequestConstants.ClientIdHeaderValue },
            { "client_secret", decodedString },
        });

        using var httpClient = HttpClientExtensions.CreateCompressionHttpClient();
        var response = await httpClient.PostAsync(requestUri, formData);
        response.EnsureSuccessStatusCode();
        string content = await response.Content.ReadAsStringAsync();
        return JsonSerializer.Deserialize(content, SavedJson.Compact.AuthResponse);
    }

    // A token can be revoked before expiry, so renew it and retry once on 401.
    private async Task<T> WithTokenRenewal<T>(Func<Task<T>> request)
    {
        try
        {
            return await request();
        }
        catch (HttpRequestWithStatusException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            await RenewAccessToken();
            return await request();
        }
    }

    public Task<string> FindChannelIconUrl(ChannelIdentifier channel, CancellationToken cancellationToken)
    {
        if (!long.TryParse(channel.ChannelId, out var userId)) return Task.FromResult<string>(null);

        return WithTokenRenewal(() => client.FindProfilePictureUrl(userId, cancellationToken));
    }

    public Task<string> GetStreamUrl(LivestreamModel livestreamModel) =>
        Task.FromResult($"{BaseUrl}{livestreamModel.ChannelIdentifier.DisplayName}");

    public Task<string> GetChatUrl(LivestreamModel livestreamModel)
        => Task.FromResult($"{BaseUrl}popout/{livestreamModel.ChannelIdentifier.DisplayName}/chat");

    public async Task<List<LivestreamQueryResult>> AddChannel(ChannelIdentifier newChannel)
    {
        var query = new GetChannelsQuery();
        if (newChannel.DisplayName == null)
            query.Slugs = [newChannel.ChannelId];
        else
            query.BroadcasterUserIds = [newChannel.ChannelId.ToInt()];

        var channelRoot = await WithTokenRenewal(() => client.GetChannels(query));

        var channel = channelRoot.Data[0];
        newChannel.OverrideChannelId(channel.BroadcasterUserId.ToString());
        newChannel.DisplayName = channel.Slug;
        monitoredChannels.Add(newChannel);

        var queryResult = MapToLivestreamQueryResult(channel, this);
        return [queryResult];
    }

    public void AddChannelWithoutQuerying(ChannelIdentifier newChannel)
    {
        monitoredChannels.Add(newChannel);
    }

    public Task RemoveChannel(ChannelIdentifier channelIdentifier)
    {
        monitoredChannels.Remove(channelIdentifier);
        return Task.CompletedTask;
    }

    public Task<List<LivestreamQueryResult>> QueryChannels(CancellationToken cancellationToken) =>
        QueryChannels(monitoredChannels, cancellationToken);

    public Task<List<LivestreamQueryResult>> QueryChannelsQuickly(CancellationToken cancellationToken) => QueryChannels(cancellationToken);

    public Task<VodsResponse> GetVods(VodQuery vodQuery) =>
        throw new NotImplementedException();

    public async Task<IReadOnlyList<StreamLanguage>> GetStreamLanguages()
    {
        // Two callers arriving at expiry must share the refresh and the resulting cache entry.
        await languageRefresh.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var cached = cacheHandler.Cache.KickStreamLanguages;
            var lifetime = TimeSpan.FromDays(7);
            if (cached is { Languages.Count: > 0 } && now - cached.FetchedAt < lifetime) return cached.Languages;

            if (now >= retryLanguagesAfter)
            {
                try
                {
                    var response = await client.GetStreamLanguages();
                    var languages = response?.Where(language => !string.IsNullOrWhiteSpace(language?.Code) && !string.IsNullOrWhiteSpace(language.Name))
                        .DistinctBy(language => language.Code, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (languages is { Length: > 0 })
                    {
                        var refreshed = new CachedStreamLanguages(now, languages);
                        cacheHandler.Update(cache => cache with { KickStreamLanguages = refreshed });
                        return languages;
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or TimeoutException or JsonException)
                {
                    // The stream API can still work when the website's language picker is unavailable.
                }

                var retryDelay = TimeSpan.FromHours(1);
                retryLanguagesAfter = now + retryDelay;
            }

            return cached is { Languages.Count: > 0 } ? cached.Languages : OfflineLanguages.Values;
        }
        finally
        {
            languageRefresh.Release();
        }
    }

    private static class OfflineLanguages
    {
        // Cold-cache fallback from https://kick.com/stream/languages
        private const string Codes = "af sq ar hy ast eu bn bs bg ca zh hr cs da nl en en-IN fil fi fr ka de el he hi hu id it ja kn kk ko ku la lt " +
                                     "ml mr mn ne fa pl pt pa qu ro ru sr sk so st es sv ta te th tr uk ur fy";
        internal static readonly StreamLanguage[] Values = StreamLanguage.FromCodes(Codes);
    }

    public async Task<TopStreamsResponse> GetTopStreams(TopStreamQuery topStreamQuery)
    {
        if (!IsAuthorized) return new TopStreamsResponse();

        var categoryIdsToQuery = new HashSet<int?>();
        foreach (var name in topStreamQuery.GameNames)
        {
            if (!categoryIds.TryGetValue(name, out var id))
            {
                await GetKnownGameNames(name);
                if (!categoryIds.TryGetValue(name, out id)) continue;
            }

            categoryIdsToQuery.Add(id);
        }

        if (topStreamQuery.GameNames.IsEmpty) categoryIdsToQuery.Add(null);
        if (categoryIdsToQuery.Count == 0) return new TopStreamsResponse();

        // The viewer-ranked endpoint accepts one category and language per request. Its top N from each
        // combination contain the overall top N. https://api.kick.com/swagger/doc.yaml
        var streams = new List<ExternalAPIs.Kick.Dto.Livestream>();
        var languages = topStreamQuery.Languages.IsEmpty ? [null] : topStreamQuery.Languages;
        foreach (var categoryId in categoryIdsToQuery)
        foreach (var language in languages)
        {
            var query = new GetLivestreamsQuery
            {
                CategoryId = categoryId,
                Language = language,
                Sort = LivestreamsSort.ViewerCount,
                Limit = topStreamQuery.Take,
            };

            var response = await WithTokenRenewal(() => client.GetLivestreams(query));
            streams.AddRange(response.Data);
        }

        var ranked = streams.OrderByDescending(stream => stream.ViewerCount).DistinctBy(stream => stream.BroadcasterUserId).Take(topStreamQuery.Take);
        var livestreamModels = ranked.Select(x =>
        {
            var broadcasterUserId = x.BroadcasterUserId.ToString();
            var channelIdentifier = new ChannelIdentifier(this, broadcasterUserId)
            {
                DisplayName = x.Slug,
            };
            return new LivestreamModel(broadcasterUserId, channelIdentifier)
            {
                DisplayName = x.Slug,
                Description = x.StreamTitle,
                Game = x.Category.Name,
                Viewers = x.ViewerCount,
                StartTime = x.StartedAt,
                BroadcasterLanguage = x.Language,
                Live = true,
                ThumbnailUrls = new ThumbnailUrls()
                {
                    Large = x.Thumbnail,
                    Small = x.Thumbnail,
                },
            };
        }).ToList();

        return new TopStreamsResponse()
        {
            LivestreamModels = livestreamModels,
            HasNextPage = false,
        };
    }

    public async Task<List<string>> GetKnownGameNames(string filterGameName)
    {
        if (!IsAuthorized) return [];

        var categories = await WithTokenRenewal(() => client.GetCategories(filterGameName?.Trim()));
        foreach (var category in categories) categoryIds[category.Name] = category.Id;

        return categories.ConvertAll(static category => category.Name);
    }

    public Task<List<LivestreamQueryResult>> GetFollowedChannels(string userName) =>
        throw new NotImplementedException();

    public Task<InitializeApiClientResult> Initialize(CancellationToken cancellationToken = default) =>
        Task.FromResult(new InitializeApiClientResult());

    private async Task<List<LivestreamQueryResult>> QueryChannels(
        IReadOnlyCollection<ChannelIdentifier> channelIdentifiers,
        CancellationToken cancellationToken)
    {
        if (channelIdentifiers.Count == 0) return [];

        // Retry failed authorization so Kick can recover without a restart.
        if (!IsAuthorized) await Authorize(screen: null);

        var query = new GetChannelsQuery()
        {
            BroadcasterUserIds = channelIdentifiers.Select(x => x.ChannelId.ToInt()).ToList(),
        };
        var channelsRoot = await WithTokenRenewal(() => client.GetChannels(query, cancellationToken));

        var queryResults = new List<LivestreamQueryResult>();
        foreach (var channel in channelsRoot.Data)
        {
            var livestreamQueryResult = MapToLivestreamQueryResult(channel, this);
            queryResults.Add(livestreamQueryResult);
        }

        return queryResults;
    }

    private static LivestreamQueryResult MapToLivestreamQueryResult(Channel channel, KickApiClient apiClient)
    {
        var broadcasterUserId = channel.BroadcasterUserId.ToString();
        var channelIdentifier = new ChannelIdentifier(apiClient, broadcasterUserId)
        {
            DisplayName = channel.Slug,
        };
        var livestreamQueryResult = new LivestreamQueryResult(channelIdentifier)
        {
            LivestreamModel = new LivestreamModel(broadcasterUserId, channelIdentifier)
            {
                DisplayName = channel.Slug,
                Description = channel.StreamTitle,
                Game = channel.Category?.Name,
                GameId = channel.Category is { Id: > 0 } category ? category.Id.ToString(CultureInfo.InvariantCulture) : null,
                Viewers = channel.Stream.ViewerCount,
                StartTime = channel.Stream.StartTime,
                BroadcasterLanguage = channel.Stream.Language,
                Live = channel.Stream.IsLive,
                ThumbnailUrls = new ThumbnailUrls()
                {
                    Large = channel.Stream.Thumbnail,
                    Small = channel.Stream.Thumbnail,
                },
            },
        };
        return livestreamQueryResult;
    }
}

public class AuthResponse
{
    [JsonPropertyName("access_token")]
    public string AccessToken { get; init; }

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; init; }

    [JsonPropertyName("token_type")]
    public string TokenType { get; init; }
}
