using System.Drawing;
using Livestream.Monitor.Core.Settings;
using Livestream.Monitor.Direct2D.Rendering;
using Livestream.Monitor.Direct2D.Widgets;

namespace Livestream.Monitor.Direct2D.Windows.Monitor;

internal sealed class StreamQualityPane(Settings settings)
{
    private const float RowHeight = 26;
    private const float Gap = 4;
    private const float ActionWidth = 26;
    private const int ActionCount = 3;
    private const float RadioHeight = 22;
    private const string QualityInputPrefix = "settings.quality.input.";
    private static readonly string[] PlatformNames = StreamQualityDraft.Platforms.Select(platform => platform.DisplayName).ToArray();
    private static readonly string[] InputIds = StreamQualityDraft.Platforms.Select(platform => QualityInputPrefix + platform.ApiName).ToArray();
    private readonly StreamQualityDraft draft = new(settings);
    private readonly IndexedValues<string> upIds = new(static i => $"settings.quality.up.{i}");
    private readonly IndexedValues<string> downIds = new(static i => $"settings.quality.down.{i}");
    private readonly IndexedValues<string> removeIds = new(static i => $"settings.quality.remove.{i}");
    private readonly List<(string Quality, string Text)> rowTexts = [];
    private Action? addQuality;
    private int selectedPlatform;
    private int drawnPlatform;

    public bool HasChanges => draft.HasChanges;

    public void SaveChanges() => draft.SaveChanges();

    public void Revert(SurfaceUi ui)
    {
        draft.Revert();

        foreach (var id in InputIds)
            if (ui.Value(id).Length != 0)
                ui.SetValue(id, "");
    }

    public void Draw(SurfaceUi ui, RectangleF body, ref float y)
    {
        drawnPlatform = selectedPlatform;
        var apiName = StreamQualityDraft.Platforms[drawnPlatform].ApiName;
        var current = Current;
        var inputId = InputIds[drawnPlatform];

        ui.TextRow(text: "Platform", body, ref y, spacing: Gap);
        ui.Combo(
            id: "settings.quality.platform",
            name: "Quality platform",
            text: PlatformNames[selectedPlatform],
            choices: PlatformNames,
            selectedIndex: selectedPlatform,
            bounds: Row(body, ref y),
            changed: SelectPlatform);

        y += SettingsPane.GroupGap;

        if (apiName != Settings.AllStreamQualitiesKey && draft.HasAllPreferences)
        {
            const uint OverrideNoteColor = 0xFFCD5C5C;
            ui.TextRow(text: "Custom preferences here replace 'All'.", body, ref y, spacing: Gap, color: OverrideNoteColor);
        }

        ui.TextRow(text: "Preferred qualities", body, ref y, spacing: Gap, weight: FontWeight.SemiBold);
        ui.TextRow(text: "Qualities are tried from top to bottom.", body, ref y, spacing: Gap, color: ui.Palette.MutedText);

        if (current.Qualities.Count == 0)
        {
            var inheritsAll = apiName != Settings.AllStreamQualitiesKey && draft.HasAllPreferences && !current.IsConfigured;
            var emptyHint = inheritsAll ? "[Using 'All' settings]" : "[Using the fallback quality]";
            ui.TextRow(emptyHint, body, ref y, spacing: SettingsPane.GroupGap, color: ui.Palette.MutedText);
        }

        for (var i = 0; i < current.Qualities.Count; i++)
        {
            var row = Row(body, ref y);
            var text = row with { Width = row.Width - (ActionWidth + Gap) * ActionCount };
            ui.Text(RowText(i, current.Qualities[i]), text);
            var up = row with { X = text.Right + Gap, Width = ActionWidth };
            var down = up with { X = up.Right + Gap };
            var remove = down with { X = down.Right + Gap };
            ui.Button(
                id: upIds[i],
                text: "↑",
                bounds: up,
                action: MoveUpActions[i],
                enabled: i > 0,
                name: "Move up");
            ui.Button(
                id: downIds[i],
                text: "↓",
                bounds: down,
                action: MoveDownActions[i],
                enabled: i < current.Qualities.Count - 1,
                name: "Move down");
            ui.Button(
                id: removeIds[i],
                text: "×",
                bounds: remove,
                action: RemoveActions[i],
                name: "Remove quality");
            y += i + 1 == current.Qualities.Count ? SettingsPane.GroupGap : Gap;
        }

        var inputRow = Row(body, ref y);
        const float AddWidth = 45;
        var input = inputRow with { Width = inputRow.Width - AddWidth - Gap };
        var add = inputRow with { X = input.Right + Gap, Width = AddWidth };
        addQuality ??= CreateAddQuality(ui);
        ui.Input(id: inputId, name: "New quality", placeholder: "Quality name, e.g. 480p", bounds: input, enter: addQuality);
        // Trimmed as a span, since trimming the text into a new string would allocate every frame.
        var value = ui.Value(inputId).AsSpan().Trim();
        var canAdd = !value.IsEmpty && !Contains(current.Qualities, value);
        ui.Button(id: "settings.quality.add", text: "Add", bounds: add, action: addQuality, enabled: canAdd);

        y += SettingsPane.GroupGap;
        ui.TextRow(text: "Fallback quality", body, ref y, spacing: Gap, weight: FontWeight.SemiBold);
        var fallback = Row(body, ref y, RadioHeight);
        var best = fallback with { Width = fallback.Width / 2 };
        var worst = best with { X = best.Right };
        ui.Radio(
            "settings.quality.best",
            "Best",
            current.FallbackQuality == FavoriteQualities.FallbackQualityOption.Best,
            best,
            SelectBestFallback,
            group: "settings.quality.fallback");
        ui.Radio(
            "settings.quality.worst",
            "Worst",
            current.FallbackQuality == FavoriteQualities.FallbackQualityOption.Worst,
            worst,
            SelectWorstFallback,
            group: "settings.quality.fallback");
    }

    // The platform the widgets were drawn for: a queued action can run after another platform is chosen but before the
    // next frame draws it.
    private FavoriteQualities Current => draft[StreamQualityDraft.Platforms[drawnPlatform].ApiName];

    // Widgets take the same delegate instances every frame, since creating them per frame allocates.
    private Action<int> SelectPlatform => field ??= index => selectedPlatform = index;
    private Action<bool> SelectBestFallback => field ??= _ => Current.FallbackQuality = FavoriteQualities.FallbackQualityOption.Best;
    private Action<bool> SelectWorstFallback => field ??= _ => Current.FallbackQuality = FavoriteQualities.FallbackQualityOption.Worst;

    private IndexedValues<Action> MoveUpActions => field ??= new(index => () => Swap(index, index - 1));
    private IndexedValues<Action> MoveDownActions => field ??= new(index => () => Swap(index, index + 1));
    private IndexedValues<Action> RemoveActions => field ??= new(Remove);

    // Queued actions for the same rows can run before the next frame draws the rows they left, so a row may be gone.
    private Action Remove(int index) => () =>
    {
        var qualities = Current.Qualities;
        if (index < qualities.Count) qualities.RemoveAt(index);
    };

    private void Swap(int first, int second)
    {
        var qualities = Current.Qualities;
        if (Math.Max(first, second) >= qualities.Count || Math.Min(first, second) < 0) return;

        (qualities[first], qualities[second]) = (qualities[second], qualities[first]);
    }

    private Action CreateAddQuality(SurfaceUi ui) => () =>
    {
        var inputId = InputIds[drawnPlatform];
        var quality = ui.Value(inputId).Trim();
        var qualities = Current.Qualities;
        if (quality.Length == 0 || Contains(qualities, quality)) return;

        qualities.Insert(0, quality);
        ui.SetValue(inputId, "");
    };

    // Rather than LINQ's Contains, which enumerates the list through an interface and so allocates every frame.
    private static bool Contains(List<string> qualities, ReadOnlySpan<char> quality)
    {
        foreach (var existing in qualities)
            if (existing.AsSpan().Equals(quality, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    // Each row's text is made again only when its quality changes.
    private string RowText(int index, string quality)
    {
        if (index == rowTexts.Count) rowTexts.Add((quality, $"{index + 1}   {quality}"));
        else if (!ReferenceEquals(rowTexts[index].Quality, quality)) rowTexts[index] = (quality, $"{index + 1}   {quality}");

        return rowTexts[index].Text;
    }

    private static RectangleF Row(RectangleF body, ref float y, float height = RowHeight)
    {
        var row = body with { Y = y, Height = height };
        y += height;
        return row;
    }
}
