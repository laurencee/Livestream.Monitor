using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExternalAPIs;
using Livestream.Monitor.Core;
using Livestream.Monitor.Core.Settings;
using Livestream.Monitor.Direct2D;
using Livestream.Monitor.Direct2D.Automation;
using Livestream.Monitor.Direct2D.Native;
using Livestream.Monitor.Direct2D.Widgets;
using Livestream.Monitor.Direct2D.Windows;
using Livestream.Monitor.Direct2D.Windows.Monitor;
using Livestream.Monitor.Model;
using Livestream.Monitor.Model.ApiClients;
using Livestream.Monitor.Model.Monitoring;
using NSubstitute;
using Xunit;

namespace Livestream.Monitor.Tests.Direct2D;

/// <summary>
/// Drives the real main window in-process with the real cursor and clicks, so its frames run as they do for a user. Frames
/// that show already loaded content, such as hover moving between rows or tiles with their previews, must allocate nothing,
/// or memory climbs until the next garbage collection. A click that changes what is shown, such as expanding a settings
/// section, may allocate a little.
/// </summary>
// A diagnostic run on request with -p:TestScope=FrameAllocation, not part of the normal test runs.
[Trait("Category", "UI")]
[Trait("Feature", "FrameAllocation")]
public sealed class MonitorWindowFrameShould
{
    private const int StreamCount = 12;

    // Longer than the preview delay, so each hovered row or tile shows its preview.
    private const int HoverMilliseconds = 120;
    private const int WarmUpHoverPairs = 4;
    private const int MeasuredHoverPairs = 4;
    private const int PreviewTimeoutMilliseconds = 10_000;

    [Fact]
    public void AllocateNothingWhileHoveringRowsAndTilesAndLittleWhileTogglingSettings()
    {
        using var server = new ThumbnailServer();
        var previousContext = SynchronizationContext.Current;
        var dispatcher = new UiDispatcher();
        SynchronizationContext.SetSynchronizationContext(dispatcher);
        Win32.GetCursorPos(out var originalCursor);
        var previousMonitor = Program.MonitorName;
        var previousIconFile = TrayIcon.IconFile;
        MonitorWindow window = null;

        try
        {
            // As the UI journeys do, the window and the cursor that hovers it stay off the primary monitor when there is another.
            if (Screen.AllScreens.FirstOrDefault(screen => !screen.Primary) is { } secondary) Program.MonitorName = secondary.DeviceName;

            // The test host has no icon of its own; the application's assembly carries it as a resource.
            TrayIcon.IconFile = typeof(Program).Assembly.Location;
            var state = CreateState(server.Url);

            using var notifications = new StreamNotifications(_ => false);
            // The dialogs look the window up only while it is open.
            // ReSharper disable once AccessToDisposedClosure, AccessToModifiedClosure
            var dialogs = new NativeDialogs(() => window);
            window = new MonitorWindow(state: state, dialogs: dialogs, notifications: notifications, notice: null);
            const nint Topmost = -1;
            const uint NoMoveOrSize = Win32.SwpNoMove | Win32.SwpNoSize | Win32.SwpNoActivate;
            Win32.SetWindowPos(window.Handle, Topmost, x: 0, y: 0, width: 0, height: 0, NoMoveOrSize);
            _ = state.Initialize();
            RunFramesUntilDrawn(window, dispatcher, "row.1");

            AssertHoverAllocatesNothing(window, dispatcher, first: "row.0", second: "row.1");

            Element(window, "top").Activate!();
            RunFramesUntilDrawn(window, dispatcher, "tile.1");
            AssertHoverAllocatesNothing(window, dispatcher, first: "tile.0", second: "tile.1");

            Element(window, "back").Activate!();
            RunFramesUntilDrawn(window, dispatcher, "row.1");
            AssertHoverAllocatesNothing(window, dispatcher, first: "row.0", second: "row.1");

            // The VOD browser draws every filter, and its tiles both footer layouts, as the platform offers them.
            Element(window, "vod").Activate!();
            RunFramesUntilDrawn(window, dispatcher, "vod.channel");
            Element(window, "vod.channel").SetText!("channel");
            RunFramesUntilDrawn(window, dispatcher, "tile.1");
            AssertHoverAllocatesNothing(window, dispatcher, first: "tile.0", second: "tile.1");

            Element(window, "back").Activate!();
            RunFramesUntilDrawn(window, dispatcher, "row.1");

            // The general section starts expanded; collapsing it keeps every section header in view for the clicks.
            const string GeneralSectionId = "settings.section.0";
            Element(window, "settings").Activate!();
            RunFramesUntilDrawn(window, dispatcher, GeneralSectionId);
            // The pane slides in, moving its headers until the slide ends.
            RunFramesFor(dispatcher, PanelSlide.DurationMilliseconds);
            Click(window, dispatcher, GeneralSectionId);
            var sectionIds = new List<string>();
            while (FindElement(window, $"settings.section.{sectionIds.Count}") != null) sectionIds.Add($"settings.section.{sectionIds.Count}");

            AssertSectionClicksAllocateLittle(window, dispatcher, sectionIds.ToArray());
        }
        finally
        {
            window?.Dispose();
            SetCursorPos(originalCursor.X, originalCursor.Y);
            Program.MonitorName = previousMonitor;
            TrayIcon.IconFile = previousIconFile;
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    // Warms the two items until any previews they show are loaded, then hovers between them while measuring. For items with
    // previews, each measured hover waits for its item's preview, so every measured hover decodes and shows a preview.
    private static void AssertHoverAllocatesNothing(
        MonitorWindow window,
        UiDispatcher dispatcher,
        string first,
        string second,
        bool showsPreview = true)
    {
        nint preview = 0;
        for (var i = 0; i < WarmUpHoverPairs; i++)
        {
            preview = HoverItem(window, dispatcher, first, preview, showsPreview);
            preview = HoverItem(window, dispatcher, second, preview, showsPreview);
        }

        var presented = window.PresentedFrames;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < MeasuredHoverPairs; i++)
        {
            HoverItem(window, dispatcher, first, preview, showsPreview);
            HoverItem(window, dispatcher, second, preview, showsPreview);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated == 0, $"Hovering between {first} and {second} allocated {allocated} bytes.");

        // Each hover changes the hover highlight, so a hover that drew nothing measured nothing.
        var redrawn = window.PresentedFrames - presented >= MeasuredHoverPairs * 2;
        Assert.True(redrawn, $"Hovering between {first} and {second} did not redraw the window.");
    }

    // Expands and collapses each settings section with real clicks, once to warm up and once while measuring, so the measured
    // frames draw every section's content.
    private static void AssertSectionClicksAllocateLittle(MonitorWindow window, UiDispatcher dispatcher, string[] sectionIds)
    {
        long largestClick = 0;

        ToggleEachSection(measure: false);
        ToggleEachSection(measure: true);

        // A loose budget: a click rebuilds the text layouts released while its section was closed and, while a UI Automation
        // client reads the window, publishes a new automation tree.
        const long MaximumClickBytes = 16 * 1024;
        Assert.True(largestClick <= MaximumClickBytes, $"A click on a settings section allocated {largestClick} bytes.");

        void ToggleEachSection(bool measure)
        {
            // The clicks land apart, since a second click on the same spot is a double click, which a section ignores.
            foreach (var id in sectionIds)
            {
                ClickSection(id, across: 0.25f, expanded: true);
                ClickSection(id, across: 0.75f, expanded: false);
            }

            void ClickSection(string id, float across, bool expanded)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                Click(window, dispatcher, id, across);
                if (measure) largestClick = Math.Max(largestClick, GC.GetAllocatedBytesForCurrentThread() - before);

                // The failure message is built only on failure, since building it allocates inside the measured clicks.
                if (Element(window, id).Has(AutomationStates.Expanded) != expanded) Assert.Fail($"Clicking {id} did not toggle it.");
            }
        }
    }

    // Hovers the item and, when it shows a preview, waits for the preview. The preview window is looked up until found, which
    // allocates, so measured hovers pass the window found while warming up.
    private static nint HoverItem(
        MonitorWindow window,
        UiDispatcher dispatcher,
        string id,
        nint preview,
        bool showsPreview)
    {
        Hover(window, dispatcher, id);
        if (!showsPreview) return preview;

        var deadline = Environment.TickCount64 + PreviewTimeoutMilliseconds;
        while ((preview != 0 ? preview : preview = FindPreviewWindow()) == 0 || !Win32.IsWindowVisible(preview))
        {
            // The failure message is built only on failure, since building it allocates inside the measured hovers.
            if (Environment.TickCount64 >= deadline) Assert.Fail($"Hovering {id} did not show its preview.");

            RunFrame(dispatcher);
        }

        return preview;
    }

    // Moves the cursor onto the item, the given fraction of its width from its left edge.
    private static void Hover(
        MonitorWindow window,
        UiDispatcher dispatcher,
        string id,
        float across = 0.5f)
    {
        var bounds = Element(window, id).Bounds;
        var scale = Win32.GetDpiForWindow(window.Handle) / (float)Win32.UserDefaultScreenDpi;
        var point = new Win32.Point
        {
            X = (int)((bounds.X + bounds.Width * across) * scale),
            Y = (int)((bounds.Y + bounds.Height / 2) * scale),
        };

        Win32.ClientToScreen(window.Handle, ref point);
        SetCursorPos(point.X, point.Y);
        RunFramesFor(dispatcher, HoverMilliseconds);
    }

    private static void Click(
        MonitorWindow window,
        UiDispatcher dispatcher,
        string id,
        float across = 0.5f)
    {
        Hover(window, dispatcher, id, across);

        const uint LeftDown = 0x0002;
        const uint LeftUp = 0x0004;
        MouseEvent(LeftDown, dx: 0, dy: 0, data: 0, extraInfo: 0);
        MouseEvent(LeftUp, dx: 0, dy: 0, data: 0, extraInfo: 0);
        RunFramesFor(dispatcher, HoverMilliseconds);
    }

    private static void RunFramesFor(UiDispatcher dispatcher, int milliseconds)
    {
        var due = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < due) RunFrame(dispatcher);
    }

    private static AutomationNode Element(MonitorWindow window, string id) =>
        FindElement(window, id) ?? throw new InvalidOperationException($"{id} is not drawn.");

    private static AutomationNode? FindElement(MonitorWindow window, string id)
    {
        // Indexed, since enumerating the list allocates and the measured hovers look elements up.
        // The drawn elements, since reading the published tree would make every changed frame publish one.
        var nodes = window.DrawnAutomation;
        // ReSharper disable once ForCanBeConvertedToForeach
        for (var i = 0; i < nodes.Count; i++)
            if (nodes[i].AutomationId == id)
                return nodes[i];

        return null;
    }

    private static void RunFramesUntilDrawn(MonitorWindow window, UiDispatcher dispatcher, string id)
    {
        var timeout = Stopwatch.StartNew();
        while (FindElement(window, id) == null)
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), $"{id} was not drawn in time.");
            RunFrame(dispatcher);
        }
    }

    // One pass of the application's message loop.
    private static void RunFrame(UiDispatcher dispatcher)
    {
        while (Win32.TryRemoveMessage(out var message))
        {
            if (DesktopWindow.PreprocessMessage(message)) continue;

            Win32.TranslateMessage(message);
            Win32.DispatchMessage(message);
        }

        dispatcher.Drain();
        DesktopWindow.ThrowIfFailed();
        DesktopWindow.TickAll();
        Thread.Sleep(1);
    }

    private static nint FindPreviewWindow()
    {
        nint preview = 0;
        EnumThreadWindows(Win32.GetCurrentThreadId(), (window, _) =>
        {
            var title = new StringBuilder(64);
            GetWindowText(window, title, title.Capacity);
            if (title.ToString() == "Stream preview") preview = window;
            return true;
        }, 0);

        return preview;
    }

    // The settings, platform and followed streams, which frames read, are plain objects: a substitute records every call, which
    // allocates.
    private static MonitorWindowState CreateState(string thumbnailUrl)
    {
        var api = new ApiClient();
        var followed = new ObservableCollection<LivestreamModel>();
        var top = new List<LivestreamModel>();

        for (var i = 0; i < StreamCount; i++)
        {
            followed.Add(Stream(api, id: $"followed{i}", thumbnailUrl, i));
            top.Add(Stream(api, id: $"top{i}", thumbnailUrl, i));
        }

        api.TopStreams = top;
        for (var i = 0; i < StreamCount; i++) api.Vods.Add(Vod(api, thumbnailUrl, i));

        var factory = Substitute.For<IApiClientFactory>();
        factory.GetAll().Returns([api]);

        return new MonitorWindowState(
            dialogs: Substitute.For<IUserDialogs>(),
            settingsHandler: new FixedSettings(),
            apiClientFactory: factory,
            monitorStreamsModel: new StreamsModel(followed));
    }

    private static LivestreamModel Stream(
        IApiClient api,
        string id,
        string thumbnailUrl,
        int index) =>
        new(id, new ChannelIdentifier(api, id))
        {
            DisplayName = id,
            Live = index % 3 != 0,
            Viewers = 1000 + index,
            Description = "Description of " + id,
            Game = "Game " + index,
            BroadcasterLanguage = "en",
            StartTime = DateTimeOffset.Now.AddHours(-1),
            ThumbnailUrls = new ThumbnailUrls { Large = $"{thumbnailUrl}{id}.png", Small = $"{thumbnailUrl}{id}.small.png" },
        };

    // Ages count whole days, so none changes while hovers are measured. Clips alternate with videos of a length that leaves no
    // room for the views beside the age, and some have no views.
    private static VodDetails Vod(IApiClient api, string thumbnailUrl, int index) => new()
    {
        Url = $"https://vods.example/{index}",
        Title = $"VOD {index} 🎮 with a title long enough to wrap onto more lines than its tile shows at once",
        Description = "Description of VOD " + index,
        Length = index % 2 == 0 ? TimeSpan.FromMinutes(42) : TimeSpan.FromHours(12.5),
        RecordedAt = DateTimeOffset.Now.AddDays(-index - 1),
        ViewCount = index % 3 == 0 ? null : 12_345_678,
        Creator = index % 2 == 0 ? "Clipper" : null,
        PreviewImage = $"{thumbnailUrl}vod{index}.png",
        ApiClient = api,
    };

    // A platform with top streams and VODs, offering every VOD filter, and no other content.
    private sealed class ApiClient : IApiClient
    {
        public List<LivestreamModel> TopStreams { get; set; } = [];
        public List<VodDetails> Vods { get; } = [];
        public string ApiName => "twitchtv";
        public bool HasChatSupport => false;
        public bool HasVodViewerSupport => true;
        public bool HasTopStreamsSupport => true;
        public bool HasTopStreamGameFilterSupport => false;
        public bool HasFollowedChannelsQuerySupport => false;
        public bool IsAuthorized => true;
        public bool CanAuthorizeWithoutUserInput => true;
        public bool HasQuickQuerySupport => false;
        public List<string> VodTypes { get; } = ["Clips"];

        public bool HasVodAgeFilter(string vodType) => true;

        public bool HasVodSortOrder(string vodType) => true;

        public Task Authorize(IUserDialogs screen) => Task.CompletedTask;

        public Task<string> GetStreamUrl(LivestreamModel livestreamModel) => Task.FromResult("");

        public Task<string> FindChannelIconUrl(ChannelIdentifier channel, CancellationToken cancellationToken) => Task.FromResult("");

        public Task<string> GetChatUrl(LivestreamModel livestreamModel) => Task.FromResult("");

        public Task<List<LivestreamQueryResult>> AddChannel(ChannelIdentifier newChannel) => Task.FromResult(new List<LivestreamQueryResult>());

        public void AddChannelWithoutQuerying(ChannelIdentifier newChannel) { }

        public Task RemoveChannel(ChannelIdentifier channelIdentifier) => Task.CompletedTask;

        public Task<List<LivestreamQueryResult>> QueryChannels(CancellationToken cancellationToken) =>
            Task.FromResult(new List<LivestreamQueryResult>());

        public Task<List<LivestreamQueryResult>> QueryChannelsQuickly(CancellationToken cancellationToken) =>
            Task.FromResult(new List<LivestreamQueryResult>());

        public Task<VodsResponse> GetVods(VodQuery vodQuery) => Task.FromResult(new VodsResponse { Vods = Vods });

        public Task<TopStreamsResponse> GetTopStreams(TopStreamQuery topStreamQuery) =>
            Task.FromResult(new TopStreamsResponse { LivestreamModels = TopStreams });

        public Task<IReadOnlyList<StreamLanguage>> GetStreamLanguages() => Task.FromResult<IReadOnlyList<StreamLanguage>>([]);

        public Task<List<string>> GetKnownGameNames(string filterGameName) => Task.FromResult(new List<string>());

        public Task<List<LivestreamQueryResult>> GetFollowedChannels(string userName) => Task.FromResult(new List<LivestreamQueryResult>());

        public Task<InitializeApiClientResult> Initialize(CancellationToken cancellationToken = default) =>
            Task.FromResult(new InitializeApiClientResult());
    }

    private sealed class FixedSettings : ISettingsHandler
    {
        public Settings Settings { get; } = new() { CheckForNewVersions = false };

        public void SaveSettings() { }

        public bool TrySavePlatformSettings(ApiPlatformSettings platform) => true;
    }

    // Followed streams that are already loaded, refreshing nothing.
    private sealed class StreamsModel(ObservableCollection<LivestreamModel> livestreams) : IMonitorStreamsModel
    {
        public ObservableCollection<LivestreamModel> Livestreams { get; } = livestreams;
        public bool Initialised => true;
        public bool CanRefreshLivestreams => true;

        public event EventHandler LivestreamsRefreshComplete { add { } remove { } }
        public event Action<LivestreamNotification> CategoryChangeNotification { add { } remove { } }
        public event EventHandler ProviderRefreshComplete { add { } remove { } }

        public void BeginInitialQuery() { }

        public Task Initialize(IUserDialogs dialogs, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task AddLivestream(ChannelIdentifier channelIdentifier, IUserDialogs dialogs) => Task.CompletedTask;

        public Task RemoveLivestream(ChannelIdentifier channelIdentifier) => Task.CompletedTask;

        public Task ImportFollows(string username, IApiClient apiClient, IUserDialogs dialogs) => Task.CompletedTask;

        public Task RefreshLivestreams() => Task.CompletedTask;

        public void IgnoreQueryFailure(string errorToIgnore) { }
    }

    /// <summary>Serves the same embedded image for every request, so previews load without the network.</summary>
    private sealed class ThumbnailServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, port: 0);
        private readonly byte[] image;

        public ThumbnailServer()
        {
            using var source = EmbeddedImages.Open(EmbeddedImages.Live);
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            image = buffer.ToArray();
            listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            _ = Task.Run(Serve);
        }

        public string Url { get; }

        public void Dispose() => listener.Stop();

        private async Task Serve()
        {
            try
            {
                while (true)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    await using var stream = client.GetStream();
                    var request = new byte[4096];
                    var read = 0;
                    var complete = false;
                    while (!complete && read < request.Length)
                    {
                        var received = await stream.ReadAsync(request.AsMemory(read));
                        if (received == 0) break;

                        read += received;
                        complete = Encoding.ASCII.GetString(request, 0, read).Contains("\r\n\r\n");
                    }

                    // A client that disconnects or sends an oversized request gets no reply.
                    if (!complete) continue;

                    var header = $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {image.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
                    await stream.WriteAsync(image);
                }
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException or IOException)
            {
                // Stopping the listener ends the loop.
            }
        }
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void MouseEvent(
        uint flags,
        int dx,
        int dy,
        uint data,
        nuint extraInfo);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int length);
}
