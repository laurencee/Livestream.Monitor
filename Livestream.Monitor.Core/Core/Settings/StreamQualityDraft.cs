using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Livestream.Monitor.Model.ApiClients;

namespace Livestream.Monitor.Core.Settings;

internal sealed class StreamQualityDraft
{
    internal static readonly (string ApiName, string DisplayName)[] Platforms =
    [
        (Settings.AllStreamQualitiesKey, "All"),
        (TwitchApiClient.API_NAME, "Twitch"),
        (KickApiClient.API_NAME, "Kick"),
        (YoutubeApiClient.API_NAME, "YouTube"),
    ];

    private readonly Settings settings;
    private readonly Dictionary<string, FavoriteQualities> drafts = new();

    public StreamQualityDraft(Settings settings)
    {
        this.settings = settings;
        Revert();
    }

    public FavoriteQualities this[string apiName] => drafts[apiName];

    public bool HasChanges
    {
        get
        {
            foreach (var (apiName, draft) in drafts)
                if (!IsSaved(apiName, draft))
                    return true;

            return false;
        }
    }

    public bool HasAllPreferences => drafts[Settings.AllStreamQualitiesKey].IsConfigured;

    public void SaveChanges()
    {
        foreach (var (apiName, draft) in drafts)
            if (!IsSaved(apiName, draft))
                settings.FavoriteApiQualities[apiName] = Copy(draft);
    }

    public void Revert()
    {
        foreach (var (apiName, _) in Platforms) drafts[apiName] = Copy(settings.GetSavedStreamQualities(apiName));
    }

    // Reads the saved entry directly, since the settings pane checks for changes every frame and reading saved preferences
    // creates defaults for platforms without them.
    private bool IsSaved(string apiName, FavoriteQualities draft)
    {
        settings.FavoriteApiQualities.TryGetValue(apiName, out var saved);
        var savedFallback = saved?.FallbackQuality ?? FavoriteQualities.FallbackQualityOption.Best;

        return draft.FallbackQuality == savedFallback &&
               CollectionsMarshal.AsSpan(draft.Qualities).SequenceEqual(CollectionsMarshal.AsSpan(saved?.Qualities));
    }

    // Copy the list so draft edits don't change saved settings.
    private static FavoriteQualities Copy(FavoriteQualities source) => new()
    {
        Qualities = source.Qualities.ToList(),
        FallbackQuality = source.FallbackQuality,
    };
}
