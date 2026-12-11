using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;

namespace Livestream.Monitor.Core.Settings;

internal static class SettingsJson
{
    private static readonly HashSet<string> IgnoredNullProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(Settings.SettingsVersion),
        nameof(Settings.CheckForNewVersions),
        nameof(Settings.DisableRefreshErrorDialogs),
        nameof(Settings.DisableMinimizeToTrayNotification),
        nameof(Settings.MetroThemeBaseColour),
        nameof(Settings.MetroThemeAccentColour),
        nameof(Settings.MinimumEventViewers),
        nameof(Settings.DisableNotifications),
        nameof(Settings.EnableCategoryChangeNotifications),
        nameof(Settings.BringToForegroundOnStreamOnline),
        nameof(Settings.StreamNotificationImage),
        nameof(Settings.UseLongStreamNotificationBanners),
        nameof(Settings.HideStreamOutputMessageBoxOnLoad),
        nameof(Settings.FavoriteApiQualities),
        nameof(Settings.ExcludeFromNotifying),
        nameof(Settings.CategoryChangeNotifications),
        nameof(Settings.ShowOnlineOnly),
        nameof(Settings.TopStreamLanguages),
        nameof(Settings.LivestreamListSortState),
    };

    internal static JsonDocumentOptions DocumentOptions { get; } = new()
    {
        AllowTrailingCommas = SavedJson.Compact.Options.AllowTrailingCommas,
        CommentHandling = SavedJson.Compact.Options.ReadCommentHandling,
    };

    internal static Settings Read(string text)
    {
        using var document = JsonDocument.Parse(text, DocumentOptions);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Null) return null;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Expected a settings object.");

        // Retain the previously read or initialized value when a hand-edited file supplies null for these properties.
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var property in root.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Null && IgnoredNullProperties.Contains(property.Name)) continue;

                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        var settings = JsonSerializer.Deserialize(buffer.WrittenSpan, SavedJson.Compact.Settings);
        settings.Twitch?.UpdateDefaultVodCommand();
        return settings;
    }
}
