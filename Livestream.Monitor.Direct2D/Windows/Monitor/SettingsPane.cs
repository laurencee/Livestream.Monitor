using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Livestream.Monitor.Core;
using Livestream.Monitor.Core.Settings;
using Livestream.Monitor.Core.UI;
using Livestream.Monitor.Core.Utility;
using Livestream.Monitor.Direct2D.Native;
using Livestream.Monitor.Direct2D.Rendering;
using Livestream.Monitor.Direct2D.Widgets;

namespace Livestream.Monitor.Direct2D.Windows.Monitor;

internal sealed class SettingsPane
{
    private const float HeaderHeight = 46;
    private const float SaveButtonHeight = 28;
    private const float Margin = 10;
    private const float RowHeight = 28;
    private const float InputHeight = 26;
    private const float InputSpacing = 6;
    private const float GroupPadding = 6;
    internal const float GroupGap = 6;
    private const float LabelSpacing = 4;
    private const float StatusSpacing = 5;
    private const float TextSize = 12;
    private const float HeadingSpacing = 8;
    private const float GroupCheckHeight = 24;
    private const float PreferenceCheckHeight = 20;
    private const float GroupInputSpacing = 2;
    private const float GroupBorderThickness = 0.5f;
    private const float GroupBorderOpacity = 0.4f;
    private const float ScrollbarSpace = VerticalScrollBar.Width + 2;
    private const float SectionGap = 10;
    private const int ScrollStep = 36;
    private const int MaximumViewerDigits = 7;
    private const int TwitchSectionIndex = 1;
    private const int KickSectionIndex = 2;
    private const int YouTubeSectionIndex = 3;
    private const int StreamNotificationsSectionIndex = 5;
    private const string MinimumViewersId = "settings.minimum";
    private const string TwitchAuthTokenId = "settings.auth";
    private static readonly string[] BaseNames = ["Base Light", "Base Dark"];
    private static readonly MetroThemeAccentColour[] Accents = Enum.GetValues<MetroThemeAccentColour>();
    private static readonly string[] AccentNames = Enum.GetNames<MetroThemeAccentColour>();
    private readonly ISettingsHandler handler;
    private readonly IUserDialogs dialogs;
    private readonly Action close;
    private readonly Action? twitchAuthChanged;
    private readonly TwitchSettings twitchDraft = new();
    private readonly KickSettings kickDraft = new();
    private readonly YouTubeSettings youTubeDraft = new();
    private readonly HashSet<string> seededInputs = [];
    private readonly Dictionary<string, PathState> paths = new(StringComparer.Ordinal);
    private readonly bool[] expanded = [true, false, false, false, false, false];
    private readonly IndexedValues<string> sectionIds = new(static i => $"settings.section.{i}");
    private readonly StreamQualityPane streamQualities;
    private PlatformSection[]? platformSections;
    private Action<string>? minimumChanged;
    private int scroll;
    private int maximumScroll;
    private string minimumViewersText;
    private string? savedTwitchAuthToken;
    private bool validMinimumViewers = true;
    private string? revealTarget;
    private RectangleF? revealBounds;
    private string? focusRevealedControl;

    public SettingsPane(
        ISettingsHandler handler,
        IUserDialogs dialogs,
        Action close,
        Action? twitchAuthChanged = null)
    {
        this.handler = handler;
        this.dialogs = dialogs;
        this.close = close;
        this.twitchAuthChanged = twitchAuthChanged;
        streamQualities = new StreamQualityPane(handler.Settings);
        var current = handler.Settings;
        CopyPlatform(current.Twitch ?? new TwitchSettings(), twitchDraft);
        savedTwitchAuthToken = twitchDraft.AuthToken;
        CopyPlatform(current.Kick ?? new KickSettings(), kickDraft);
        CopyPlatform(current.YouTube ?? new YouTubeSettings(), youTubeDraft);
        minimumViewersText = current.MinimumEventViewers.ToString(CultureInfo.InvariantCulture);
        ScrollBar = new VerticalScrollBar(SetScroll);
    }

    public VerticalScrollBar ScrollBar { get; }
    public bool HasQualityChanges => streamQualities.HasChanges;

    internal async Task<bool> ConfirmUpdateRestart(SurfaceUi ui)
    {
        var savedMinimum = handler.Settings.MinimumEventViewers.ToString(CultureInfo.InvariantCulture);
        if (minimumViewersText != savedMinimum || HasQualityChanges || RevealPendingPlatform(ui))
        {
            return await dialogs.Confirm(
                title: "Unsaved settings",
                message: "Discard unsaved settings and restart?",
                affirmative: "Discard",
                negative: "Keep editing");
        }

        return true;
    }

    public void DiscardQualityChanges(SurfaceUi ui) => streamQualities.Revert(ui);

    public bool OwnsInput(string id) => seededInputs.Contains(id) || id.StartsWith("settings.", StringComparison.Ordinal);

    public bool RevealPendingPlatform(SurfaceUi ui)
    {
        SyncTwitchAuth(ui, handler.Settings.Twitch);
        foreach (var section in Sections(ui))
        {
            if (Matches(section.Draft, section.Saved)) continue;

            // Executable availability can change while this draft is open.
            paths.Clear();
            Reveal(section.Index, section.FindInvalidPath() == null ? section.SaveId : section.RevertId);
            return true;
        }

        return false;
    }

    // The sections' actions act on the UI the pane draws with.
    private PlatformSection[] Sections(SurfaceUi ui) =>
        platformSections ??=
        [
            new PlatformSection(
                pane: this,
                ui: ui,
                index: TwitchSectionIndex,
                name: "Twitch",
                draft: twitchDraft,
                findSaved: static settings => settings.Twitch,
                defaults: new TwitchSettings()),
            new PlatformSection(
                pane: this,
                ui: ui,
                index: KickSectionIndex,
                name: "Kick",
                draft: kickDraft,
                findSaved: static settings => settings.Kick,
                defaults: new KickSettings()),
            new PlatformSection(
                pane: this,
                ui: ui,
                index: YouTubeSectionIndex,
                name: "YouTube",
                draft: youTubeDraft,
                findSaved: static settings => settings.YouTube,
                defaults: new YouTubeSettings()),
        ];

    public void Draw(SurfaceUi ui, RectangleF bounds)
    {
        ui.Overlay();
        ui.Fill(bounds, ui.Palette.Panel);
        ui.Border(bounds, ui.Palette.Border);
        var closeBounds = new RectangleF(x: bounds.X + Margin, y: bounds.Y + 9, width: 28, height: 28);
        ui.RightChevronButton(id: "settings.close", bounds: closeBounds, action: close, name: "Close");
        var titleBounds = new RectangleF(x: bounds.X + 47, y: bounds.Y + 5, width: bounds.Width - 57, height: 36);
        ui.Text("Settings", titleBounds, size: 22);

        var body = new RectangleF(
            x: bounds.X + Margin,
            y: bounds.Y + HeaderHeight,
            width: bounds.Width - Margin * 2,
            height: Math.Max(0, bounds.Height - HeaderHeight - Margin)
        );

        scroll = Math.Clamp(scroll, 0, maximumScroll);
        var y = body.Y - scroll;
        ui.PushClip(body);
        DrawExpander(ui, body, ref y, index: 0, title: "General settings");
        if (expanded[0]) DrawGeneral(ui, body, ref y);
        y += SectionGap;
        DrawExpander(ui, body, ref y, index: StreamNotificationsSectionIndex, title: "Stream Notifications");
        if (expanded[StreamNotificationsSectionIndex]) DrawStreamNotifications(ui, body, ref y);
        y += SectionGap;
        SyncTwitchAuth(ui, handler.Settings.Twitch);
        foreach (var section in Sections(ui))
        {
            DrawPlatformSection(ui, body, ref y, section);
            y += SectionGap;
        }

        const int StreamQualitySectionIndex = 4;
        DrawExpander(ui, body, ref y, index: StreamQualitySectionIndex, title: "Stream quality");
        if (expanded[StreamQualitySectionIndex])
        {
            streamQualities.Draw(ui, body with { Width = body.Width - ScrollbarSpace }, ref y);
            var saveBounds = Row(body, ref y, SaveButtonHeight);
            ui.Button(
                id: "settings.save",
                text: "Save stream quality",
                bounds: saveBounds,
                action: SaveStreamQualityAction,
                enabled: streamQualities.HasChanges
            );
        }

        ui.PopClip();

        var viewport = (int)body.Height;
        var extent = (int)MathF.Ceiling(y + scroll - body.Top);
        maximumScroll = Math.Max(0, extent - viewport);

        ScrollToRevealedControl(ui, body);

        var barBounds = body with { X = body.Right - VerticalScrollBar.Width, Width = VerticalScrollBar.Width };
        var scrollbarExtent = viewport >= VerticalScrollBar.MinimumDraggableHeight ? extent : viewport;
        ScrollBar.Update(area: barBounds, extent: scrollbarExtent, viewport, offset: scroll, lineSize: ScrollStep);
        ScrollBar.Draw(ui, automationPrefix: "settings");
    }

    public void Scroll(int steps) => SetScroll(Math.Clamp(scroll - steps * ScrollStep, 0, maximumScroll));

    public bool ScrollWithKey(int key)
    {
        var pageHeight = (int)ScrollBar.Bounds.Height;
        var next = key switch
        {
            VirtualKey.PageUp => Math.Max(0, scroll - pageHeight),
            VirtualKey.PageDown => Math.Min(maximumScroll, scroll + pageHeight),
            VirtualKey.Home => 0,
            VirtualKey.End => maximumScroll,
            _ => scroll,
        };

        if (next == scroll) return false;

        SetScroll(next);
        return true;
    }

    private void SetScroll(int offset)
    {
        if (offset == scroll) return;

        scroll = offset;
        revealTarget = null;
        focusRevealedControl = null;
    }

    public void FocusRevealedControl(SurfaceUi ui)
    {
        if (focusRevealedControl is not { } id) return;

        focusRevealedControl = null;
        ui.Focus(id);
    }

    private void Reveal(int index, string id)
    {
        expanded[index] = true;
        revealTarget = id;
    }

    private void ScrollToRevealedControl(SurfaceUi ui, RectangleF body)
    {
        var nextScroll = Math.Min(scroll, maximumScroll);
        if (revealBounds is { } target)
        {
            if (!body.Contains(target))
            {
                var topMargin = Math.Max(0, (body.Height - target.Height) / 2);
                var offset = target.Top - body.Top - topMargin;
                nextScroll = Math.Clamp(scroll + (int)MathF.Round(offset), 0, maximumScroll);
            }

            if (nextScroll == scroll && body.Contains(target))
            {
                focusRevealedControl = revealTarget;
                ui.Invalidate?.Invoke();
            }
        }

        if (nextScroll == scroll || revealBounds == null) revealTarget = null;
        revealBounds = null;
        if (nextScroll == scroll) return;

        scroll = nextScroll;
        ui.Invalidate?.Invoke();
    }

    private void DrawGeneral(SurfaceUi ui, RectangleF body, ref float y)
    {
        DrawTextRow(ui, "Changes save automatically.", body, ref y, spacing: GroupGap, color: ui.Palette.MutedText);
        var current = handler.Settings;
        var themes = Row(body, ref y, InputHeight);
        var baseBounds = new RectangleF(x: themes.X + 5, y: themes.Y, width: 108, height: InputHeight);
        var accentBounds = new RectangleF(x: themes.X + 123, y: themes.Y, width: 132, height: InputHeight);
        var baseIndex = handler.Settings.MetroThemeBaseColour == MetroThemeBaseColour.BaseDark ? 1 : 0;
        var accentIndex = Array.IndexOf(Accents, handler.Settings.MetroThemeAccentColour);
        ui.Combo(
            id: "settings.base",
            name: "Base Theme",
            text: "Base Theme",
            choices: BaseNames,
            selectedIndex: baseIndex,
            bounds: baseBounds,
            changed: SetBaseThemeAction,
            keepOpen: true
        );
        ui.Combo(
            id: "settings.accent",
            name: "Accent Colour",
            text: "Accent Colour",
            choices: AccentNames,
            selectedIndex: accentIndex,
            bounds: accentBounds,
            changed: SetAccentAction,
            keepOpen: true
        );

        y += GroupGap;
        var checkboxesTop = y;
        var checkboxesBody = BeginGroup(body, ref y);
        DrawCheck(
            ui,
            checkboxesBody,
            ref y,
            "settings.versions",
            "Check for new app versions",
            current.CheckForNewVersions,
            SaveCheckForNewVersions,
            height: PreferenceCheckHeight,
            toolTip: "When unchecked, app version checks on startup are disabled."
        );
        DrawCheck(
            ui,
            checkboxesBody,
            ref y,
            "settings.refresherrors",
            "Disable refresh error dialogs",
            current.DisableRefreshErrorDialogs,
            SaveDisableRefreshErrorDialogs,
            height: PreferenceCheckHeight,
            toolTip: "When checked, refresh failure dialogs are disabled."
        );
        DrawCheck(
            ui,
            checkboxesBody,
            ref y,
            "settings.traypopup",
            "Disable minimize to tray popup",
            current.DisableMinimizeToTrayNotification,
            SaveDisableMinimizeToTrayNotification,
            height: PreferenceCheckHeight,
            toolTip: "When checked, the first minimize-to-tray popup after launch is disabled."
        );
        DrawCheck(
            ui,
            checkboxesBody,
            ref y,
            "settings.output",
            "Hide stream output on load",
            current.HideStreamOutputMessageBoxOnLoad,
            SaveHideStreamOutputMessageBoxOnLoad,
            height: PreferenceCheckHeight,
            toolTip: "When checked, the stream output box is hidden after a successful launch."
        );
        EndGroup(ui, body, checkboxesTop, ref y);

        const float OpenFileGap = 4;
        y += OpenFileGap;
        var openBounds = Row(body, ref y, RowHeight);
        const string DocumentSymbol = "\uE8A5";
        ui.Button(id: "settings.openfile", text: "Open settings file", bounds: openBounds, action: OpenSettingsAction, symbol: DocumentSymbol);
    }

    private void DrawStreamNotifications(SurfaceUi ui, RectangleF body, ref float y)
    {
        DrawTextRow(ui, "Changes save automatically.", body, ref y, spacing: GroupGap, color: ui.Palette.MutedText);
        var current = handler.Settings;
        var minimumTop = y;
        var minimumBody = BeginGroup(body, ref y);
        var label = DrawTextRow(ui, text: "Popular alert threshold (viewers; 0 = off)", minimumBody, ref y, spacing: LabelSpacing);
        const string MinimumToolTip =
            "Minimum number of viewers for a stream to be shown in a notification as a popular or event stream.\n" +
            "This helps you not miss out on special events or popular streams.";

        ui.ToolTip(id: "settings.minimum.label", label, MinimumToolTip);
        var inputBounds = DrawInput(
            ui,
            minimumBody,
            ref y,
            id: MinimumViewersId,
            name: "Popular alert threshold",
            minimumViewersText,
            placeholder: "",
            minimumChanged ??= CreateMinimumChanged(ui),
            spacing: GroupInputSpacing,
            toolTip: MinimumToolTip,
            commit: SaveMinimumViewersAction);

        DrawTextRow(ui, "Saves on Enter or when you leave the field.", minimumBody, ref y, spacing: GroupInputSpacing, color: ui.Palette.MutedText);

        if (!validMinimumViewers)
        {
            const string ErrorMessage = "Enter a viewer threshold, or 0 to turn it off.";
            var errorColor = InvalidFieldColor(ui.Palette);
            var error = DrawTextRow(ui: ui, text: ErrorMessage, body: minimumBody, y: ref y, spacing: GroupInputSpacing, color: errorColor);
            MarkInvalidInput(ui: ui, id: MinimumViewersId, inputBounds: inputBounds, statusBounds: error, viewportHeight: body.Height);
        }

        EndGroup(ui, body, minimumTop, ref y);

        var checkboxesTop = y;
        var checkboxesBody = BeginGroup(body, ref y);
        DrawCheck(
            ui,
            checkboxesBody,
            ref y,
            "settings.notifications",
            "Disable notifications",
            current.DisableNotifications,
            SaveDisableNotifications,
            height: PreferenceCheckHeight,
            toolTip: "When checked, all notifications are disabled."
        );
        DrawCheck(
            ui,
            checkboxesBody,
            ref y,
            "settings.categorychangenotifications",
            "Enable category change notifications",
            current.EnableCategoryChangeNotifications,
            SaveEnableCategoryChangeNotifications,
            height: PreferenceCheckHeight,
            toolTip: "Show category changes for all followed streams with Enable Notifications turned on."
        );
        DrawCheck(
            ui,
            checkboxesBody,
            ref y,
            "settings.foregroundonstreamonline",
            "Bring app forward on live alerts",
            current.BringToForegroundOnStreamOnline,
            SaveBringToForegroundOnStreamOnline,
            height: PreferenceCheckHeight,
            toolTip: "When a followed stream goes live and the app isn't minimized, bring the app window to the foreground."
        );
        EndGroup(ui, body, checkboxesTop, ref y);

        var notificationTop = y;
        var notificationBody = BeginGroup(body, ref y);
        DrawTextRow(ui, text: "Stream notification image", notificationBody, ref y, spacing: LabelSpacing);
        var image = Row(notificationBody, ref y, PreferenceCheckHeight);
        var channelIcon = image with { Width = image.Width / 2 };
        var liveThumbnail = channelIcon with { X = channelIcon.Right };
        ui.Radio(
            "settings.notificationimage.icon",
            "Channel icon",
            current.StreamNotificationImage == StreamNotificationImage.ChannelIcon,
            channelIcon,
            SaveChannelIconImage,
            group: "settings.notificationimage");
        ui.Radio(
            "settings.notificationimage.thumbnail",
            "Live thumbnail",
            current.StreamNotificationImage == StreamNotificationImage.LiveThumbnail,
            liveThumbnail,
            SaveLiveThumbnailImage,
            group: "settings.notificationimage");
        y += InputSpacing;

        DrawTextRow(ui, text: "Stream notification popup duration", notificationBody, ref y, spacing: LabelSpacing);
        var duration = Row(notificationBody, ref y, PreferenceCheckHeight);
        var shortBanner = duration with { Width = duration.Width / 2 };
        var longBanner = shortBanner with { X = shortBanner.Right };
        ui.Radio(
            "settings.bannerduration.short",
            "Short",
            !current.UseLongStreamNotificationBanners,
            shortBanner,
            SaveShortBanners,
            group: "settings.bannerduration");
        ui.Radio(
            "settings.bannerduration.long",
            "Long",
            current.UseLongStreamNotificationBanners,
            longBanner,
            SaveLongBanners,
            group: "settings.bannerduration");
        y += GroupInputSpacing;
        EndGroup(ui, body, notificationTop, ref y);
    }

    private Action<string> CreateMinimumChanged(SurfaceUi ui) => value =>
    {
        if (value.Length > MaximumViewerDigits || value.Any(character => !char.IsAsciiDigit(character)))
        {
            ui.SetValue(MinimumViewersId, minimumViewersText);
            return;
        }

        minimumViewersText = value;
        validMinimumViewers = value.Length != 0;
    };

    private void DrawPlatformSection(
        SurfaceUi ui,
        RectangleF body,
        ref float y,
        PlatformSection section)
    {
        var platform = section.Draft;
        var edited = !Matches(platform, section.Saved);
        DrawExpander(ui, body, ref y, section.Index, section.Name, edited);
        if (!expanded[section.Index]) return;

        if (platform is TwitchSettings twitch)
        {
            var authTop = y;
            var authBody = BeginGroup(body, ref y);
            DrawTextRow(ui, text: "Auth token", authBody, ref y, spacing: LabelSpacing);
            const string AuthToolTip =
                "Optional Twitch OAuth token. Delete it from settings.json and relaunch the app to reauthorize.";

            DrawInput(
                ui,
                authBody,
                ref y,
                TwitchAuthTokenId,
                name: "Auth token",
                twitch.AuthToken,
                "",
                SetTwitchAuthToken,
                spacing: GroupInputSpacing,
                toolTip: AuthToolTip
            );
            const string BypassToolTip = "When checked, Livestream Monitor sends its Twitch client id so an OAuth " +
                                         "token is not required to launch streams.";

            DrawCheck(
                ui,
                authBody,
                ref y,
                "settings.bypass",
                "Bypass OAuth to Twitch",
                twitch.PassthroughClientId,
                SetTwitchPassthroughClientId,
                height: GroupCheckHeight,
                toolTip: BypassToolTip
            );
            EndGroup(ui, body, authTop, ref y);
        }

        var hint = platform is TwitchSettings ? "Args support {url} and {auth_token}." : "Args support {url}.";
        DrawCommand(ui, body, ref y, section.Stream, hint);
        y += SectionGap;
        DrawCommand(ui, body, ref y, section.Vod, hint);
        y += SectionGap;
        DrawCommand(ui, body, ref y, section.Chat, hint);
        y += SectionGap;

        var invalidPath = edited ? section.FindInvalidPath() : null;
        var status = !edited ? section.SavedStatus :
            invalidPath == null ? section.UnsavedStatus : section.InvalidPathStatus;

        var statusBounds = DrawTextRow(ui, status, body, ref y, spacing: LabelSpacing);
        var actions = Row(body, ref y, SaveButtonHeight);
        const float ActionGap = 6;
        var actionWidth = (actions.Width - ActionGap * 2) / 3;
        var saveBounds = actions with { Width = actionWidth };
        var revertBounds = saveBounds with { X = saveBounds.Right + ActionGap };
        var canSave = edited && invalidPath == null;
        ui.Button(id: section.SaveId, text: "Save", bounds: saveBounds, action: section.Save, enabled: canSave, name: section.SaveName);
        ui.Button(
            id: section.RevertId,
            text: "Revert",
            bounds: revertBounds,
            action: section.Revert,
            enabled: edited,
            name: section.RevertName
        );

        if (invalidPath != null)
        {
            var errorBounds = saveBounds with { X = revertBounds.Right + ActionGap };
            ui.Button(
                id: section.ShowErrorId,
                text: "Show error",
                bounds: errorBounds,
                action: section.ShowError,
                accent: true,
                toolTip: "Show the command path blocking Save"
            );
        }

        if (revealTarget == section.SaveId || revealTarget == section.RevertId)
        {
            var target = RectangleF.Union(statusBounds, actions);
            revealBounds = target.Height <= body.Height ? target : actions;
        }
    }

    private void DrawCommand(
        SurfaceUi ui,
        RectangleF body,
        ref float y,
        CommandSection section,
        string hint)
    {
        var command = section.Command;
        DrawTextRow(ui, section.Title, body, ref y, spacing: HeadingSpacing, weight: FontWeight.SemiBold);
        var pathTop = y;
        var pathBody = BeginGroup(body, ref y);
        DrawTextRow(ui, text: "File path", pathBody, ref y, spacing: LabelSpacing);
        var inputBounds = DrawInput(
            ui,
            pathBody,
            ref y,
            section.PathId,
            name: section.PathName,
            command.FilePath,
            "",
            section.SetPath,
            spacing: GroupInputSpacing,
            toolTip: "Enter a command name on PATH or a full executable path."
        );

        var state = ResolvePath(command.FilePath);
        var statusColor = state.Valid ? ui.Palette.Text : InvalidFieldColor(ui.Palette);
        const float HintFontSize = 11;
        var status = DrawTextRow(ui, state.Message, pathBody, ref y, spacing: GroupInputSpacing, color: statusColor, size: HintFontSize);
        if (!state.Valid) MarkInvalidInput(ui: ui, id: section.PathId, inputBounds: inputBounds, statusBounds: status, viewportHeight: body.Height);
        EndGroup(ui, body, pathTop, ref y);

        var argsTop = y;
        var argsBody = BeginGroup(body, ref y);
        DrawTextRow(ui, text: "Arguments", argsBody, ref y, spacing: LabelSpacing);
        DrawTextRow(ui, hint, argsBody, ref y, spacing: StatusSpacing, color: ui.Palette.MutedText, size: HintFontSize);
        DrawInput(
            ui,
            argsBody,
            ref y,
            section.ArgsId,
            name: section.ArgsName,
            command.Args,
            "",
            section.SetArgs,
            spacing: GroupInputSpacing
        );
        EndGroup(ui, body, argsTop, ref y);

        var captureTop = y;
        var captureBody = BeginGroup(body, ref y);
        DrawCheck(
            ui,
            captureBody,
            ref y,
            section.StandardOutputId,
            "Capture stdout",
            command.CaptureStandardOutput,
            section.SetCaptureStandardOutput,
            height: GroupCheckHeight
        );
        DrawCheck(
            ui,
            captureBody,
            ref y,
            section.StandardErrorId,
            "Capture stderr",
            command.CaptureErrorOutput,
            section.SetCaptureErrorOutput,
            height: GroupCheckHeight
        );
        EndGroup(ui, body, captureTop, ref y, spacing: 0);
    }

    private static RectangleF BeginGroup(RectangleF body, ref float y)
    {
        y += GroupPadding;
        return body with { X = body.X + GroupPadding, Width = body.Width - GroupPadding * 2 };
    }

    private static void EndGroup(
        SurfaceUi ui,
        RectangleF body,
        float top,
        ref float y,
        float spacing = GroupGap)
    {
        y += GroupPadding;
        var border = new RectangleF(x: body.X, y: top, width: body.Width - ScrollbarSpace, height: y - top);
        var color = ui.Palette.IsDark
            ? Theme.Blend(ui.Palette.Panel, ui.Palette.Border, GroupBorderOpacity)
            : ui.Palette.Border;

        var thickness = ui.Palette.IsDark ? GroupBorderThickness : 1;
        ui.Border(border, color, thickness);
        y += spacing;
    }

    private void DrawExpander(
        SurfaceUi ui,
        RectangleF body,
        ref float y,
        int index,
        string title,
        bool edited = false)
    {
        const uint DarkThemeUnsaved = 0xFFFFD166;
        const uint LightThemeUnsaved = 0xFF8A4A00;
        var statusColor = ui.Palette.IsDark ? DarkThemeUnsaved : LightThemeUnsaved;
        var bounds = Row(body, ref y, RowHeight);
        ui.Expander(
            sectionIds[index],
            title,
            expanded[index],
            bounds,
            SetExpanded[index],
            status: edited ? "(unsaved)" : null,
            statusColor: statusColor);
        if (expanded[index]) y += GroupGap;
    }

    private RectangleF DrawInput(
        SurfaceUi ui,
        RectangleF body,
        ref float y,
        string id,
        string name,
        string? value,
        string placeholder,
        Action<string> changed,
        float spacing = InputSpacing,
        string? toolTip = null,
        Action? commit = null)
    {
        var bounds = Row(body, ref y, InputHeight);
        y += spacing;
        if (seededInputs.Add(id)) ui.SetValue(id, value ?? "");
        ui.Input(id, name, placeholder, bounds, changed, enter: commit, toolTip: toolTip, lostFocus: commit);
        return bounds;
    }

    private static void DrawCheck(
        SurfaceUi ui,
        RectangleF body,
        ref float y,
        string id,
        string text,
        bool value,
        Action<bool> changed,
        float height = RowHeight,
        string? toolTip = null)
    {
        var bounds = Row(body, ref y, height);
        ui.Check(id, text, value, bounds, changed, toolTip: toolTip);
    }

    private static RectangleF Row(RectangleF body, ref float y, float height)
    {
        var bounds = new RectangleF(x: body.X, y: y, width: body.Width - ScrollbarSpace, height: height);
        y += height;
        return bounds;
    }

    private static RectangleF DrawTextRow(
        SurfaceUi ui,
        string text,
        RectangleF body,
        ref float y,
        float spacing,
        uint? color = null,
        float size = TextSize,
        FontWeight weight = FontWeight.Normal)
    {
        var content = body with { Width = body.Width - ScrollbarSpace };
        return ui.TextRow(text, content, ref y, spacing, color, size, weight);
    }

    private void MarkInvalidInput(
        SurfaceUi ui,
        string id,
        RectangleF inputBounds,
        RectangleF statusBounds,
        float viewportHeight)
    {
        ui.Border(RectangleF.Inflate(inputBounds, -1, -1), InvalidFieldColor(ui.Palette));
        if (revealTarget != id) return;

        var target = RectangleF.Union(inputBounds, statusBounds);
        revealBounds = target.Height <= viewportHeight ? target : inputBounds;
    }

    private static uint InvalidFieldColor(ThemePalette palette)
    {
        const uint DarkThemeError = 0xFFFFADAD;
        const uint LightThemeError = 0xFFB00020;
        return palette.IsDark ? DarkThemeError : LightThemeError;
    }

    // Widgets take the same delegate instances every frame, since creating them per frame allocates.
    private Action<int> SetBaseThemeAction => field ??= SetBaseTheme;
    private Action<int> SetAccentAction => field ??= SetAccent;
    private Action SaveMinimumViewersAction => field ??= SaveMinimumViewers;
    private Action SaveStreamQualityAction => field ??= SaveStreamQuality;
    private Action OpenSettingsAction => field ??= () => _ = OpenSettings();
    private Action<bool> SaveCheckForNewVersions => field ??= value => SavePreference(() => handler.Settings.CheckForNewVersions = value);

    private Action<bool> SaveDisableRefreshErrorDialogs =>
        field ??= value => SavePreference(() => handler.Settings.DisableRefreshErrorDialogs = value);

    private Action<bool> SaveDisableMinimizeToTrayNotification =>
        field ??= value => SavePreference(() => handler.Settings.DisableMinimizeToTrayNotification = value);

    private Action<bool> SaveHideStreamOutputMessageBoxOnLoad =>
        field ??= value => SavePreference(() => handler.Settings.HideStreamOutputMessageBoxOnLoad = value);

    private Action<bool> SaveDisableNotifications => field ??= value => SavePreference(() => handler.Settings.DisableNotifications = value);

    private Action<bool> SaveEnableCategoryChangeNotifications =>
        field ??= value => SavePreference(() => handler.Settings.EnableCategoryChangeNotifications = value);

    private Action<bool> SaveBringToForegroundOnStreamOnline =>
        field ??= value => SavePreference(() => handler.Settings.BringToForegroundOnStreamOnline = value);

    private Action<bool> SaveChannelIconImage =>
        field ??= _ => SavePreference(() => handler.Settings.StreamNotificationImage = StreamNotificationImage.ChannelIcon);

    private Action<bool> SaveLiveThumbnailImage =>
        field ??= _ => SavePreference(() => handler.Settings.StreamNotificationImage = StreamNotificationImage.LiveThumbnail);

    private Action<bool> SaveShortBanners => field ??= _ => SavePreference(() => handler.Settings.UseLongStreamNotificationBanners = false);
    private Action<bool> SaveLongBanners => field ??= _ => SavePreference(() => handler.Settings.UseLongStreamNotificationBanners = true);
    private Action<string> SetTwitchAuthToken => field ??= value => twitchDraft.AuthToken = value;
    private Action<bool> SetTwitchPassthroughClientId => field ??= value => twitchDraft.PassthroughClientId = value;

    private IndexedValues<Action<bool>> SetExpanded => field ??= new(index => value => expanded[index] = value);

    private void SetBaseTheme(int index) =>
        handler.Settings.MetroThemeBaseColour = index == 0 ? MetroThemeBaseColour.BaseLight : MetroThemeBaseColour.BaseDark;

    private void SetAccent(int index) => handler.Settings.MetroThemeAccentColour = Accents[index];

    private void SyncTwitchAuth(SurfaceUi ui, TwitchSettings? saved)
    {
        var authToken = saved?.AuthToken;
        if (authToken == savedTwitchAuthToken) return;

        // Browser authorization can update the saved token while Settings is open.
        if ((twitchDraft.AuthToken ?? "") == (savedTwitchAuthToken ?? ""))
        {
            twitchDraft.AuthToken = authToken!;
            if (seededInputs.Contains(TwitchAuthTokenId)) ui.SetValue(TwitchAuthTokenId, authToken ?? "");
        }

        savedTwitchAuthToken = authToken;
    }

    private void SavePreference(Action change)
    {
        change();
        handler.SaveSettings();
    }

    private void SaveMinimumViewers()
    {
        if (!int.TryParse(minimumViewersText, NumberStyles.None, CultureInfo.InvariantCulture, out var minimum)) return;

        var current = handler.Settings;
        if (current.MinimumEventViewers == minimum) return;

        current.MinimumEventViewers = minimum;
        handler.SaveSettings();
    }

    private void SaveStreamQuality()
    {
        if (!streamQualities.HasChanges) return;

        streamQualities.SaveChanges();
        handler.SaveSettings();
    }

    private async Task OpenSettings()
    {
        try
        {
            var start = new ProcessStartInfo(SettingsHandler.SettingsFileName) { UseShellExecute = true };
            Process.Start(start);
        }
        catch (Exception exception)
        {
            var message = $"Failed to open settings file '{SettingsHandler.SettingsFileName}' {Environment.NewLine}" +
                          exception.ExtractErrorMessage();

            await dialogs.ShowMessage("Error", message);
        }
    }

    private PathState ResolvePath(string? path)
    {
        path ??= "";
        if (paths.TryGetValue(path, out var cached)) return cached;

        var valid = WindowsCommandResolver.TryResolveExecutable(path, out var resolved);
        var message = valid ? "Resolved: " + resolved : "Unable to resolve this command or executable path.";
        if (string.IsNullOrWhiteSpace(path)) message = "Enter a command name or full executable path.";
        var state = new PathState(valid, message);
        paths.Add(path, state);
        return state;
    }

    private static bool Matches(ApiPlatformSettings first, ApiPlatformSettings second) =>
        MatchesCommand(first.StreamCommand, second.StreamCommand) &&
        MatchesCommand(first.VodCommand, second.VodCommand) &&
        MatchesCommand(first.ChatCommand, second.ChatCommand) &&
        (first is not TwitchSettings twitch ||
         second is TwitchSettings saved && (twitch.AuthToken ?? "") == (saved.AuthToken ?? "") &&
         twitch.PassthroughClientId == saved.PassthroughClientId);

    private static bool MatchesCommand(ExecCommand first, ExecCommand? second) =>
        (first.FilePath ?? "") == (second?.FilePath ?? "") && (first.Args ?? "") == (second?.Args ?? "") &&
        first.CaptureStandardOutput == (second?.CaptureStandardOutput ?? false) &&
        first.CaptureErrorOutput == (second?.CaptureErrorOutput ?? false);

    private static void CopyPlatform(ApiPlatformSettings source, ApiPlatformSettings target)
    {
        CopyCommand(source.StreamCommand, target.StreamCommand ??= new ExecCommand());
        CopyCommand(source.VodCommand, target.VodCommand ??= new ExecCommand());
        CopyCommand(source.ChatCommand, target.ChatCommand ??= new ExecCommand());

        if (source is TwitchSettings twitch && target is TwitchSettings saved)
        {
            saved.AuthToken = twitch.AuthToken;
            saved.PassthroughClientId = twitch.PassthroughClientId;
        }
    }

    private static void CopyCommand(ExecCommand? source, ExecCommand target)
    {
        target.FilePath = (source?.FilePath)!;
        target.Args = (source?.Args)!;
        target.CaptureStandardOutput = source?.CaptureStandardOutput ?? false;
        target.CaptureErrorOutput = source?.CaptureErrorOutput ?? false;
    }

    private sealed record PathState(bool Valid, string Message);

    /// <summary>One platform's draft commands with the ids, text and actions its section draws every frame.</summary>
    private sealed class PlatformSection(
        SettingsPane pane,
        SurfaceUi ui,
        int index,
        string name,
        ApiPlatformSettings draft,
        Func<Settings, ApiPlatformSettings?> findSaved,
        ApiPlatformSettings defaults)
    {
        public int Index { get; } = index;
        public string Name { get; } = name;
        public ApiPlatformSettings Draft { get; } = draft;
        public CommandSection Stream { get; } = new(pane: pane, id: name + ".stream", title: "Stream command", command: draft.StreamCommand);
        public CommandSection Vod { get; } = new(pane: pane, id: name + ".vod", title: "VOD command", command: draft.VodCommand);
        public CommandSection Chat { get; } = new(pane: pane, id: name + ".chat", title: "Chat command", command: draft.ChatCommand);
        public string SaveId { get; } = "settings." + name + ".save";
        public string RevertId { get; } = "settings." + name + ".revert";
        public string ShowErrorId { get; } = "settings." + name + ".showerror";
        public string SaveName { get; } = $"Save {name} settings";
        public string RevertName { get; } = $"Revert {name} changes";
        public string SavedStatus { get; } = $"{name} settings saved.";
        public string UnsavedStatus { get; } = $"{name} has unsaved changes.";
        public string InvalidPathStatus { get; } = $"{name} has an invalid command path.";

        // Settings without this platform compare against its defaults, which nothing modifies.
        public ApiPlatformSettings Saved => findSaved(pane.handler.Settings) ?? defaults;

        public Action Save => field ??= SaveDraft;
        public Action Revert => field ??= RevertDraft;
        public Action ShowError => field ??= RevealInvalidPath;

        public string? FindInvalidPath()
        {
            if (!pane.ResolvePath(Stream.Command.FilePath).Valid) return Stream.PathId;
            if (!pane.ResolvePath(Vod.Command.FilePath).Valid) return Vod.PathId;
            if (!pane.ResolvePath(Chat.Command.FilePath).Valid) return Chat.PathId;

            return null;
        }

        private void SaveDraft()
        {
            var saved = Saved;
            if (saved is TwitchSettings currentTwitch) pane.SyncTwitchAuth(ui, currentTwitch);
            if (Matches(Draft, saved)) return;

            pane.paths.Clear();
            if (FindInvalidPath() != null) return;

            var updated = Draft switch
            {
                TwitchSettings => (ApiPlatformSettings)new TwitchSettings(),
                KickSettings => new KickSettings(),
                YouTubeSettings => new YouTubeSettings(),
                _ => throw new InvalidOperationException($"{Draft.GetType().Name} has no saved settings type."),
            };

            CopyPlatform(Draft, updated);
            if (!pane.handler.TrySavePlatformSettings(updated))
            {
                _ = pane.dialogs.ShowMessage("Unable to save settings", "Check that settings.json is writable and try again.");
                return;
            }

            if (updated is TwitchSettings updatedTwitch && saved is TwitchSettings previous &&
                (updatedTwitch.AuthToken != previous.AuthToken || updatedTwitch.PassthroughClientId != previous.PassthroughClientId))
            {
                pane.twitchAuthChanged?.Invoke();
            }
        }

        private void RevertDraft()
        {
            var saved = Saved;
            if (saved is TwitchSettings savedTwitch) ui.SetValue(TwitchAuthTokenId, savedTwitch.AuthToken ?? "");

            Stream.Reset(ui, saved.StreamCommand);
            Vod.Reset(ui, saved.VodCommand);
            Chat.Reset(ui, saved.ChatCommand);
            CopyPlatform(saved, Draft);
        }

        private void RevealInvalidPath()
        {
            if (FindInvalidPath() is { } path) pane.Reveal(Index, path);
        }
    }

    /// <summary>One command of a platform draft with the ids, names and setters its inputs and checks use.</summary>
    private sealed class CommandSection(
        SettingsPane pane,
        string id,
        string title,
        ExecCommand command)
    {
        public string Title { get; } = title;
        public ExecCommand Command { get; } = command;
        public string PathId { get; } = id + ".path";
        public string ArgsId { get; } = id + ".args";
        public string StandardOutputId { get; } = "settings." + id + ".stdout";
        public string StandardErrorId { get; } = "settings." + id + ".stderr";
        public string PathName { get; } = $"{title} file path";
        public string ArgsName { get; } = $"{title} arguments";

        public Action<string> SetPath => field ??= value =>
        {
            pane.paths.Remove(value);
            Command.FilePath = value;
        };

        public Action<string> SetArgs => field ??= value => Command.Args = value;
        public Action<bool> SetCaptureStandardOutput => field ??= value => Command.CaptureStandardOutput = value;
        public Action<bool> SetCaptureErrorOutput => field ??= value => Command.CaptureErrorOutput = value;

        public void Reset(SurfaceUi ui, ExecCommand? saved)
        {
            ui.SetValue(PathId, saved?.FilePath ?? "");
            ui.SetValue(ArgsId, saved?.Args ?? "");
        }
    }
}
