using System.Collections.Immutable;
using System.Drawing;
using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace Livestream.Monitor.Direct2D.Windows.Monitor;

internal sealed partial class MonitorWindow
{
    private const string LanguageMenuId = "language.choices.list";
    private const int FiltersLeft = 133;
    private const int FilterLabelWidth = 68;
    private const int CategoryWidth = 175;
    private const int LanguageWidth = 160;
    private const int RefreshButtonWidth = 22;
    private static readonly StringComparer FilterComparer = StringComparer.OrdinalIgnoreCase;
    private ImmutableArray<string> selectedCategories = [];
    private bool settingFilterText;

    private float FilterSpace => ClientSize.Width - FiltersLeft - RefreshButtonWidth - 3 * ControlPadding;
    private bool ShowFilterLabels => FilterSpace >= CategoryWidth + LanguageWidth + 2 * FilterLabelWidth;
    private float CompactFieldWidth => Math.Max(DropDownArrowWidth, FilterSpace / 2);
    private RectangleF CategoryBounds => new(
        x: FiltersLeft + (ShowFilterLabels ? FilterLabelWidth : 0),
        y: ToolbarTop,
        width: ShowFilterLabels ? CategoryWidth : Math.Min(CategoryWidth, CompactFieldWidth),
        height: ToolbarControlHeight);
    private RectangleF LanguageBounds => new(
        x: CategoryBounds.Right + ControlPadding + (ShowFilterLabels ? FilterLabelWidth : 0),
        y: ToolbarTop,
        width: ShowFilterLabels ? LanguageWidth : Math.Min(LanguageWidth, CompactFieldWidth),
        height: ToolbarControlHeight);

    private void DrawTopStreamFilters()
    {
        if (ShowFilterLabels)
        {
            Ui.Text("Categories", CategoryBounds with { X = FiltersLeft, Width = FilterLabelWidth });
            Ui.Text("Languages", LanguageBounds with { X = CategoryBounds.Right + ControlPadding, Width = FilterLabelWidth });
        }

        DrawFilter(
            id: "game",
            buttonId: "game.choices",
            name: "Categories",
            placeholder: "All categories",
            bounds: CategoryBounds,
            menuId: GameSuggestionsMenuId,
            changed: GameFilterChanged,
            open: FindGameSuggestions,
            lostFocus: CancelGameSuggestionsAction,
            enabled: SelectedProvider.HasTopStreamGameFilterSupport);

        DrawFilter(
            id: "language",
            buttonId: "language.choices",
            name: "Languages",
            placeholder: "All languages",
            LanguageBounds,
            LanguageMenuId,
            changed: LanguageFilterChanged,
            open: ShowLanguagesAction,
            lostFocus: null,
            enabled: state.LanguageNames.Count > 0);
    }

    private Action<string> GameFilterChanged => field ??= text => FilterTextChanged("game", GameSuggestionsMenuId, text);
    private Action<string> LanguageFilterChanged => field ??= text => FilterTextChanged("language", LanguageMenuId, text);
    private Action FindGameSuggestions => field ??= () => _ = FindGames();
    private Action CancelGameSuggestionsAction => field ??= CancelGameSuggestions;
    private Action ShowLanguagesAction => field ??= ShowLanguages;
    private Action ApplyTopStreamFiltersAction => field ??= ApplyTopStreamFilters;

    private void DrawFilter(
        string id,
        string buttonId,
        string name,
        string placeholder,
        RectangleF bounds,
        string menuId,
        Action<string> changed,
        Action open,
        Action? lostFocus,
        bool enabled)
    {
        var value = Ui.Value(id);
        const string Help = "Tick choices or enter comma-separated names and press Enter.";
        var help = value.Length == 0 ? Help : value;
        Ui.Input(
            id,
            name,
            placeholder,
            bounds,
            changed,
            ApplyTopStreamFiltersAction,
            enabled,
            clear: true,
            toolTip: help,
            trailing: DropDownArrowWidth,
            lostFocus: lostFocus);

        var arrow = bounds with { X = bounds.Right - DropDownArrowWidth, Width = DropDownArrowWidth };
        Ui.DropDownButton(buttonId, id, arrow, bounds, open, menuId, enabled, name: name);
    }

    private void FilterTextChanged(string id, string menuId, string text)
    {
        if (settingFilterText) return;

        if (id == "game") CancelGameSuggestions();
        else Ui.CloseMenu(menuId);

        if (text.Length == 0)
        {
            if (id == "game") selectedCategories = [];
            else SaveLanguages([]);

            QueueTopStreamFilterQuery();
        }
        else if (id == "game")
        {
            gameSuggestionsDue = Environment.TickCount64 + GameSuggestionDelayMilliseconds;
        }
    }

    private void ApplyTopStreamFilters()
    {
        var languages = new List<string>();
        foreach (var token in ReadFilterValues(Ui.Value("language")))
        {
            if (token.Length == 0) continue;

            var code = FindLanguageCode(token);
            if (code == null)
            {
                var message = $"Choose a stream language supported by this platform or enter its code. Unrecognised language: {token}";
                _ = dialogs.ShowMessage("Unknown stream language", message);
                return;
            }

            if (!languages.Contains(code)) languages.Add(code);
        }

        CancelGameSuggestions();
        Ui.CloseMenu();

        ImmutableArray<string> categories = [.. ReadFilterValues(Ui.Value("game")).Where(name => name.Length != 0).Distinct(FilterComparer)];
        var categoriesChanged = !selectedCategories.AsSpan().SequenceEqual(categories.AsSpan());
        selectedCategories = categories;
        RestoreFilterText("game");

        var languagesChanged = SaveLanguages([.. languages]);

        if (categoriesChanged || languagesChanged) QueueTopStreamFilterQuery();
        else if (!state.Busy) _ = Query();
    }

    private bool SaveLanguages(ImmutableArray<string> codes)
    {
        var settings = state.SettingsHandler.Settings;
        var changed = !state.SelectedLanguageCodes.AsSpan().SequenceEqual(codes.AsSpan());
        if (changed)
        {
            // Keep preferences exclusive to the other platform across provider switches.
            settings.TopStreamLanguages = [.. codes, .. settings.TopStreamLanguages.Where(code => code != null && !state.LanguageNames.ContainsKey(code))];
            state.SettingsHandler.SaveSettings();
        }

        RestoreFilterText("language");
        return changed;
    }

    private string? FindLanguageCode(string token)
    {
        return state.LanguageNames.FirstOrDefault(pair => FilterComparer.Equals(pair.Key, token) || FilterComparer.Equals(pair.Value, token)).Key;
    }

    private async Task FindGames(bool automatic = false)
    {
        gameSuggestionsDue = 0;
        if (IsClosed || HasDialog || state.Page != MonitorPage.TopStreams || !SelectedProvider.HasTopStreamGameFilterSupport) return;
        if (automatic && !Ui.HasFocus("game")) return;

        var provider = SelectedProvider;
        var text = Ui.Value("game");
        var values = ReadFilterValues(text);
        var last = values[^1];
        var filter = selectedCategories.Contains(last, FilterComparer) ? "" : last;

        try
        {
            await state.QueryGameSuggestions(provider, filter, ShowGames);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            // Typed category filters remain usable if the suggestion request fails.
        }

        void ShowGames(IReadOnlyList<string> suggestions)
        {
            if (IsClosed || HasDialog || Ui.HasMenu || SelectedProvider != provider || Ui.Value("game") != text) return;
            if (automatic && !Ui.HasFocus("game")) return;

            if (filter.Length != 0 && !suggestions.Contains(last, FilterComparer)) values.RemoveAt(values.Count - 1);
            values.RemoveAll(string.IsNullOrEmpty);

            Ui.CheckedDropDown(
                GameSuggestionsMenuId,
                "Category choices",
                CategoryBounds,
                "game",
                values,
                suggestions,
                chosen =>
                {
                    selectedCategories = [.. chosen];
                    RestoreFilterText("game");
                    QueueTopStreamFilterQuery();
                });
        }
    }

    private void ShowLanguages()
    {
        var values = ReadFilterValues(Ui.Value("language"));
        var selected = new List<string>();
        foreach (var token in values)
            if (FindLanguageCode(token) is { } code)
                selected.Add(state.LanguageNames[code]);

        var last = values[^1];
        var filter = FindLanguageCode(last) == null ? last : "";
        var options = state.LanguageNames.Values.Where(name => name.Contains(filter, StringComparison.OrdinalIgnoreCase)).Order(FilterComparer);
        var preferred = GetPreferredNames(ReadWindowsLanguages(), state.LanguageNames);

        Ui.CheckedDropDown(
            LanguageMenuId,
            "Language choices",
            LanguageBounds,
            "language",
            selected,
            options,
            chosen =>
            {
                SaveLanguages([.. chosen.Select(name => FindLanguageCode(name)!)]);
                QueueTopStreamFilterQuery();
            },
            preferred);
    }

    private void RestoreFilterText(string id)
    {
        var labels = id == "game" ? selectedCategories.Select(Quote)
            : state.SelectedLanguageCodes.Select(code => Quote(state.LanguageNames[code]));

        var text = string.Join(", ", labels);
        settingFilterText = true;
        try
        {
            Ui.SetValue(id, text);
        }
        finally
        {
            settingFilterText = false;
        }

        static string Quote(string value) =>
            value.Contains(',') || value.Contains('"') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    // Keep the last token, including a blank one, so suggestions can complete it. Quoting preserves commas in category names.
    private static List<string> ReadFilterValues(string text)
    {
        var values = new List<string>();
        var token = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"')
                {
                    token.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (ch == ',' && !quoted)
            {
                values.Add(token.ToString().Trim());
                token.Clear();
            }
            else
            {
                token.Append(ch);
            }
        }

        values.Add(token.ToString().Trim());
        return values;
    }

    private static string[] ReadWindowsLanguages()
    {
        // The ordered Preferred languages list in Windows Settings includes input-only languages.
        const string Profile = @"HKEY_CURRENT_USER\Control Panel\International\User Profile";
        try
        {
            if (Registry.GetValue(Profile, "Languages", null) is string[] { Length: > 0 } languages) return languages;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Restricted profiles can still promote the current display language.
        }

        return [CultureInfo.CurrentUICulture.Name];
    }

    internal static List<string> GetPreferredNames(IEnumerable<string> tags, IReadOnlyDictionary<string, string> names)
    {
        var preferred = new List<string>();
        foreach (var tag in tags)
        {
            var name = Match(tag);
            if (name != null && !preferred.Contains(name, FilterComparer)) preferred.Add(name);
        }

        return preferred;

        string? Match(string tag)
        {
            if (names.TryGetValue(tag, out var name)) return name;

            var parts = tag.Split('-');
            // Providers can use a regional code without the script present in a Windows language tag.
            if (parts is [var primary, { Length: 4 }, { Length: 2 or 3 } region, ..] && names.TryGetValue($"{primary}-{region}", out name)) return name;

            for (var end = tag.LastIndexOf('-'); end > 0; end = tag.LastIndexOf('-', end - 1))
                if (names.TryGetValue(tag[..end], out name))
                    return name;

            var alias = parts[0].ToLowerInvariant() switch
            {
                "nb" or "nn" => "no",
                "fil" => "tl",
                "tl" => "fil",
                _ => null,
            };
            return alias != null && names.TryGetValue(alias, out name) ? name : null;
        }
    }
}
