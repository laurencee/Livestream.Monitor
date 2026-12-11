using System;
using System.Linq;
using Interop.UIAutomationClient;
using Xunit;

namespace Livestream.Monitor.Tests.Ui;

/// <summary>
/// The end-to-end user journey through the main window, driven through UI Automation. It runs as most users do, with a
/// Twitch token and followed streams, and covers in one launch what updates most often break: loading saved data, list
/// bindings and drawing, enabled states, provider queries, paging and data shared between pages.
/// </summary>
[Trait("Category", "UI")]
[Collection(UiApplicationCollection.Name)]
public class Direct2DFrontendShould
{
    [Fact]
    public void ManageFollowedStreamsAndBrowseTopStreamsAndVods()
    {
        using var profile = UiTestProfile.Create();
        const int CompactWindowWidth = 570;
        using var window = FrontendWindow.Launch(profile, CompactWindowWidth);
        RunMainJourney(window);

        var saved = profile.ReadSetting("TopStreamLanguages");
        Assert.True(saved.HasValue);
        Assert.Equal(["en", "es"], saved.Value.EnumerateArray().Select(code => code.GetString()));
    }

    /// <summary>The main journey through a launched frontend.</summary>
    private static void RunMainJourney(FrontendWindow window)
    {
        var followed = UiTestProfile.FollowedChannels;
        var ascending = followed.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

        const string SavedStreams = "The saved followed streams";
        window.WaitForRows(names => SameNames(names, followed), SavedStreams, FrontendWindow.StartupTimeout);

        // Filtering narrows the list, and clearing the filter restores it.
        window.SetText("filter", followed[0]);
        window.WaitForRows(names => names.SequenceEqual([followed[0]]), $"Only {followed[0]}");
        window.SetText("filter", "");
        window.WaitForRows(names => SameNames(names, followed), "Every followed stream after clearing the filter");

        // The first sort by name is ascending and the next descending.
        var nameHeader = window.Element("column.1");
        FrontendWindow.Invoke(nameHeader);
        window.WaitForRows(names => names.SequenceEqual(ascending), "Streams sorted by ascending name");
        FrontendWindow.Invoke(nameHeader);
        var descending = followed.OrderDescending(StringComparer.CurrentCultureIgnoreCase).ToArray();
        window.WaitForRows(names => names.SequenceEqual(descending), "Streams sorted by descending name");

        // A channel can be added only once a name is entered.
        window.WaitUntilDisabled("add");
        window.SetText("channel", "a channel");
        window.Element("add");
        window.SetText("channel", "");
        window.WaitUntilDisabled("add");

        // Top Streams offers the providers with one selected, and its next page shows other streams.
        window.InvokeUntil("top", () => window.Find("page.next") != null, "The Top Streams page");
        var firstPage = window.DisplayedText(WaitForStreamTile(window, previous: null));
        var providers = window.Element("provider");
        var choices = window.OpenItems("provider", "provider", "Providers with text in the drop-down");
        var selection = FrontendWindow.Selection(providers);
        var shown = choices.Select(window.DisplayedText).ToArray();
        Assert.Equal(["Kick", "Twitch"], shown.Order());
        var seen = "";
        var oneSelected = "One of the shown providers selected";
        window.WaitFor(ShownSelection, FrontendWindow.StepTimeout, oneSelected, Seen);

        // Closed without choosing, which would query the provider again.
        FrontendWindow.ExpandCollapse(providers).Collapse();
        window.InvokeUntil("page.next", () => window.ShowsText("Page 2"), "Page 2 of the top streams");
        WaitForStreamTile(window, firstPage);

        VerifyTopStreamFilters(window);

        // The VOD viewer offers the followed channels and lists a chosen channel's VODs.
        window.InvokeUntil("vod", () => window.Find("vod.channels") != null, "The VOD viewer");

        window.Element("vod.type");
        var vodProviders = window.OpenItems("provider", "provider", "VOD providers");
        Assert.Equal(["Twitch", "YouTube"], vodProviders.Select(window.DisplayedText).Order());
        var youtube = Assert.Single(vodProviders, item => window.DisplayedText(item) == "YouTube");
        FrontendWindow.Choose(youtube, window.Element("provider"));
        string[] youtubeTypes = ["Videos", "Shorts", "Streams"];
        window.OpenItems("vod.type", "vod.type", "YouTube VOD types", ready: labels => labels.SequenceEqual(youtubeTypes));
        FrontendWindow.ExpandCollapse(window.Element("vod.type")).Collapse();
        Assert.Equal("Newest", FrontendWindow.Value(window.Element("vod.sort")).CurrentValue);

        vodProviders = window.OpenItems("provider", "provider", "VOD providers");
        var twitch = Assert.Single(vodProviders, item => window.DisplayedText(item) == "Twitch");
        FrontendWindow.Choose(twitch, window.Element("provider"));
        Assert.Null(window.Find("vod.age"));
        var vodTypes = window.OpenItems("vod.type", "vod.type", "Twitch VOD types");
        Assert.Equal(["VODs", "Clips", "Highlights", "Uploads"], vodTypes.Select(window.DisplayedText));

        // Only clips offer the age filter, and they are always most viewed first.
        FrontendWindow.Choose(vodTypes[1], window.Element("vod.type"));
        Assert.Equal("7 days", FrontendWindow.Value(window.Element("vod.age")).CurrentValue);
        Assert.Null(window.Find("vod.sort"));
        vodTypes = window.OpenItems("vod.type", "vod.type", "Twitch VOD types");
        FrontendWindow.Choose(vodTypes[0], window.Element("vod.type"));
        window.WaitFor(() => window.Find("vod.age") == null ? window : null, FrontendWindow.StepTimeout, "No age filter for VODs");

        var knownChannels = "The followed channels in the VOD viewer";
        var known = window.OpenItems("vod.channels", "vod.known", knownChannels, ready: KnownChannelsShown);
        FrontendWindow.Choose(known[0], window.Element("vod.known"));
        var vod = window.Element("tile.0", FrontendWindow.QueryTimeout);
        Assert.False(string.IsNullOrWhiteSpace(window.DisplayedText(vod)), "The first VOD shows no text.");
        VerifyVodProviderFallback(window);

        bool KnownChannelsShown(string[] labels) => labels.Order(StringComparer.CurrentCultureIgnoreCase).SequenceEqual(ascending);

        string Seen() => seen;

        IUIAutomationElement ShownSelection()
        {
            var items = FrontendWindow.Elements(selection.GetCurrentSelection());
            var item = items is [var only] ? only : null;
            seen = $"selected [{string.Join(", ", items.Select(window.DisplayedText))}]";
            return item != null && shown.Contains(window.DisplayedText(item)) ? item : null;
        }
    }

    private static void VerifyTopStreamFilters(FrontendWindow window)
    {
        const string GameMenu = "game.suggestions";
        const string LanguageMenu = "language.choices.list";
        const string Chatting = "Just Chatting";
        const string Minecraft = "Minecraft";

        window.AssertInsideWindow("language.choices");
        window.AssertInsideWindow("refresh");
        window.SetText("game", "Just Chatt");
        Toggle("game", GameMenu, Chatting, wasChecked: false);
        WaitForMatches([Chatting], []);
        Assert.True(window.ShowsText("Page 1"));
        Toggle("game", GameMenu, Chatting, wasChecked: true);
        WaitForValue("game", "");

        window.SetText("language", "Engl");
        Toggle("language", LanguageMenu, "English", wasChecked: false);
        WaitForMatches([], ["en"]);
        Toggle("language", LanguageMenu, "English", wasChecked: true);
        WaitForValue("language", "");

        window.SetText("game", Chatting + ", Minecraf");
        Toggle("game", GameMenu, Minecraft, wasChecked: false);
        WaitForValue("game", Chatting + ", " + Minecraft);

        window.SetText("language", "en, Span");
        Toggle("language", LanguageMenu, "Spanish", wasChecked: false);
        WaitForValue("language", "English, Spanish");
        WaitForMatches([Chatting, Minecraft], ["en", "es"]);

        // Switching platforms restores the language preference. Enter both Kick categories directly.
        var providers = window.OpenItems("provider", "provider", "Top Streams platforms");
        var kick = providers.Single(item => window.DisplayedText(item) == "Kick");
        var platformChoice = (IUIAutomationSelectionItemPattern)kick.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId);
        platformChoice.Select();
        WaitForValue("game", "");
        WaitForValue("language", "English, Spanish");
        window.SetText("game", Chatting + ", " + Minecraft);
        FrontendWindow.Invoke(window.Element("refresh", FrontendWindow.QueryTimeout));
        WaitForMatches([Chatting, Minecraft], ["en", "es"]);

        void Toggle(
            string input,
            string menu,
            string name,
            bool wasChecked)
        {
            var items = window.OpenItems(input + ".choices", menu, name + " in the filter list", labels => labels.Contains(name));
            var item = items.Single(choice => window.DisplayedText(choice) == name);
            var toggle = FrontendWindow.Toggle(item);
            Assert.Equal(wasChecked ? ToggleState.ToggleState_On : ToggleState.ToggleState_Off, toggle.CurrentToggleState);
            toggle.Toggle();
        }

        void WaitForValue(string input, string expected)
        {
            window.WaitFor(() => FrontendWindow.Value(window.Element(input)).CurrentValue == expected ? window : null,
                FrontendWindow.StepTimeout, $"The {input} field to contain '{expected}'");
        }

        void WaitForMatches(string[] categories, string[] languages)
        {
            var description = $"Streams matching categories [{string.Join(", ", categories)}] and languages [{string.Join(", ", languages)}]";
            window.WaitFor(MatchingTiles, FrontendWindow.QueryTimeout, description);

            IUIAutomationElement[] MatchingTiles()
            {
                var tiles = window.VisibleListItems("tiles");
                if (tiles.Length == 0) return null;

                foreach (var tile in tiles)
                {
                    if (categories.Length != 0 && !window.Texts(tile).Intersect(categories).Any()) return null;
                    if (languages.Length == 0) continue;

                    var status = tile.CurrentItemStatus;
                    if (!languages.Any(code => status.EndsWith("Broadcast language: " + code, StringComparison.OrdinalIgnoreCase))) return null;
                }

                return tiles;
            }
        }
    }

    private static void VerifyVodProviderFallback(FrontendWindow window)
    {
        window.InvokeUntil("back", () => window.Find("channel") != null, "The followed channels page");
        var providers = window.OpenItems("provider", "provider", "Followed channel providers");
        Assert.Equal(["Kick", "Twitch", "YouTube"], providers.Select(window.DisplayedText).Order());
        ChooseProvider(providers, "Kick");

        window.InvokeUntil("vod", () => window.Find("vod.channels") != null, "The VOD viewer");
        AssertSelectedProvider("Twitch");

        window.InvokeUntil("back", () => window.Find("channel") != null, "The followed channels page");
        AssertSelectedProvider("Kick");

        window.InvokeUntil("vod", () => window.Find("vod.channels") != null, "The VOD viewer");
        var vodProviders = window.OpenItems("provider", "provider", "VOD providers");
        ChooseProvider(vodProviders, "YouTube");
        AssertSelectedProvider("YouTube");

        void ChooseProvider(IUIAutomationElement[] choices, string name)
        {
            var choice = choices.Single(item => window.DisplayedText(item) == name);
            FrontendWindow.Choose(choice, window.Element("provider"));
        }

        void AssertSelectedProvider(string name)
        {
            var choices = window.OpenItems("provider", "provider", "Providers with a selection");
            var selected = Assert.Single(choices, item =>
                FrontendWindow.SelectionItem(item).CurrentIsSelected != 0);
            Assert.Equal(name, window.DisplayedText(selected));
            FrontendWindow.ExpandCollapse(window.Element("provider")).Collapse();
        }
    }

    // The first top stream tile showing a viewer count, once it shows a stream other than the previous one.
    private static IUIAutomationElement WaitForStreamTile(FrontendWindow window, string previous)
    {
        return window.WaitFor(FindTile, FrontendWindow.QueryTimeout, "A top stream tile with a viewer count");

        IUIAutomationElement FindTile()
        {
            if (window.Find("tile.0") is not { } tile) return null;

            var texts = window.Texts(tile);
            var counted = texts.Any(text => text.StartsWith("Viewers:", StringComparison.Ordinal));
            return counted && window.DisplayedText(tile) != previous ? tile : null;
        }
    }

    private static bool SameNames(string[] names, string[] expected) =>
        names.Length == expected.Length && !expected.Except(names).Any();
}
