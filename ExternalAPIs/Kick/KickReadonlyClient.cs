using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ExternalAPIs.Kick.Dto;
using ExternalAPIs.Kick.Query;

namespace ExternalAPIs.Kick;

public class KickReadonlyClient : IKickReadonlyClient
{
    private const int MaxConcurrentRequests = 4;
    private readonly SemaphoreSlim requestSlots = new(MaxConcurrentRequests);
    private string accessToken;

    public async Task<LivestreamsRoot> GetLivestreams(GetLivestreamsQuery query, CancellationToken cancellationToken = default)
    {
        var urlBuilder = new StringBuilder(RequestConstants.LivestreamsEndpoint);

        var queryParams = new List<string>();
        if (query.BroadcasterUserIds.Any())
            queryParams.Add($"broadcaster_user_id={string.Join("&broadcaster_user_id=", query.BroadcasterUserIds)}");

        if (query.Limit.HasValue)
            queryParams.Add($"limit={query.Limit.Value}");

        if (query.CategoryId.HasValue)
            queryParams.Add($"category_id={query.CategoryId}");

        if (query.Language != null)
            queryParams.Add($"language={Uri.EscapeDataString(query.Language)}");

        if (query.Page > 1)
            queryParams.Add($"page={query.Page}");

        switch (query.Sort)
        {
            case LivestreamsSort.ViewerCount:
                queryParams.Add("sort=viewer_count");
                break;
            case LivestreamsSort.StartedAt:
                queryParams.Add("sort=started_at");
                break;
        }

        if (queryParams.Count > 0)
        {
            urlBuilder.Append("?");
            for (int i = 0; i < queryParams.Count; i++)
            {
                urlBuilder.Append(queryParams[i]);
                if (i + 1 != queryParams.Count) urlBuilder.Append('&');
            }
        }

        var requestUrl = urlBuilder.ToString();
        var response = await ExecuteRequest<LivestreamsRoot>(requestUrl, cancellationToken);
        return response;
    }

    public async Task<ChannelsRoot> GetChannels(GetChannelsQuery query, CancellationToken cancellationToken = default)
    {
        string parameter;
        List<string> values;
        if (query.Slugs.Count > 0)
        {
            parameter = "slug";
            values = query.Slugs;
        }
        else if (query.BroadcasterUserIds.Count > 0)
        {
            parameter = "broadcaster_user_id";
            values = query.BroadcasterUserIds.Select(x => x.ToString()).ToList();
        }
        else
        {
            throw new ArgumentException($"Either {nameof(query.Slugs)} or {nameof(query.BroadcasterUserIds)} must be set");
        }

        // Channels accepts at most 50 IDs or slugs, independently of the livestream result limit.
        // https://api.kick.com/swagger/doc.json
        const int MaxChannelsPerRequest = 50;
        var tasks = new List<Task<ChannelsRoot>>();
        for (var i = 0; i < values.Count; i += MaxChannelsPerRequest)
        {
            var batch = values.Skip(i).Take(MaxChannelsPerRequest).Select(Uri.EscapeDataString);
            var parameters = string.Join($"&{parameter}=", batch);
            var requestUrl = $"{RequestConstants.ChannelsEndpoint}?{parameter}={parameters}";
            tasks.Add(ExecuteRequest<ChannelsRoot>(requestUrl, cancellationToken));
        }

        var responses = await Task.WhenAll(tasks);
        return new ChannelsRoot
        {
            Data = responses.SelectMany(x => x.Data).ToList(),
            Message = responses[0].Message,
        };
    }

    // The website's broadcast language picker is public. Never send the API access token to this host.
    public async Task<List<StreamLanguage>> GetStreamLanguages()
    {
        var timeout = TimeSpan.FromSeconds(3);

        using var deadline = new CancellationTokenSource(timeout);
        return await HttpClientExtensions.ExecuteRequest<List<StreamLanguage>>(RequestConstants.StreamLanguagesEndpoint, deadline.Token);
    }

    public async Task<List<Category>> GetCategories(string name)
    {
        var request = RequestConstants.CategoriesEndpoint;
        if (!string.IsNullOrEmpty(name))
        {
            // Kick's category name search accepts 3–100 characters. https://api.kick.com/swagger/doc.yaml
            const int MinimumNameLength = 3;
            const int MaximumNameLength = 100;
            if (name.Length is < MinimumNameLength or > MaximumNameLength) return [];

            request += "?name=" + Uri.EscapeDataString(name);
        }

        var response = await ExecuteRequest<ResponseRoot<List<Category>>>(request);
        return response.Data ?? [];
    }

    public async Task<string> FindProfilePictureUrl(long userId, CancellationToken cancellationToken)
    {
        var id = userId.ToString(CultureInfo.InvariantCulture);
        var request = $"{RequestConstants.KickApiRoot}/users?id={id}";
        var response = await ExecuteRequest<ResponseRoot<List<User>>>(request, cancellationToken);
        return response?.Data?.FirstOrDefault()?.ProfilePicture;
    }

    public void SetAccessToken(string token)
    {
        accessToken = token;
    }

    private async Task<T> ExecuteRequest<T>(string request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(accessToken)) throw new InvalidOperationException("Access token is not set.");

        await requestSlots.WaitAsync(cancellationToken);
        try
        {
            using var httpClient = HttpClientExtensions.CreateCompressionHttpClient();
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            return await httpClient.ExecuteRequest<T>(request, cancellationToken);
        }
        finally
        {
            requestSlots.Release();
        }
    }
}
