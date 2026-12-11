using System.Runtime.InteropServices;

namespace Livestream.Monitor.Direct2D.Native;

/// <summary>Monitor lookups in device pixels, for saved window placement.</summary>
internal static unsafe class Monitors
{
    private const int MinimumDeviceLength = 1;

    public static Win32.Rect GetWorkArea(Win32.Point point) => GetMonitorWorkArea(Win32.MonitorFromPoint(point, Win32.MonitorDefaultToNearest));

    // Windows uses the pre-minimize bounds to find the monitor of a minimized window.
    public static Win32.Rect GetWindowWorkArea(nint window) => GetMonitorWorkArea(Win32.MonitorFromWindow(window, Win32.MonitorDefaultToNearest));

    /// <summary>The primary monitor's height in logical units at the system DPI.</summary>
    public static float PrimaryScreenHeight =>
        Win32.GetSystemMetrics(Win32.SmCyScreen) * Win32.UserDefaultScreenDpi / (float)Win32.GetDpiForSystem();

    /// <summary>
    /// The work area of the monitor with the device name, or null while no such monitor is attached. The search allocates
    /// nothing, since a preview shown on a named monitor looks it up each time it shows.
    /// </summary>
    public static Win32.Rect? FindWorkArea(string? deviceName)
    {
        if (string.IsNullOrEmpty(deviceName)) return null;

        fixed (char* name = deviceName)
        {
            var search = new DeviceSearch { Name = name, NameLength = deviceName.Length };
            Win32.EnumDisplayMonitors(deviceContext: 0, clip: 0, callback: &FindDevice, data: (nint)(&search));
            return search.Found ? search.WorkArea : null;
        }
    }

    [UnmanagedCallersOnly]
    private static int FindDevice(
        nint monitor,
        nint _,
        nint __,
        nint data)
    {
        const int Continue = 1;
        const int Stop = 0;
        var search = (DeviceSearch*)data;
        if (!TryGetInfo(monitor, out var info)) return Continue;

        var name = MemoryMarshal.CreateReadOnlySpan(ref info.DeviceName[0], Win32.MonitorInfoEx.DeviceNameLength);
        var end = name.IndexOf('\0');
        if (end >= 0) name = name[..end];

        var wanted = new ReadOnlySpan<char>(search->Name, search->NameLength);
        if (!name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return Continue;

        search->WorkArea = info.WorkArea;
        search->Found = true;
        return Stop;
    }

    public static (int X, int Y) ClampToWorkArea(
        double preferredX,
        double preferredY,
        int width,
        int height,
        Win32.Rect workArea)
    {
        width = Math.Max(width, MinimumDeviceLength);
        height = Math.Max(height, MinimumDeviceLength);
        int x = width >= workArea.Width
            ? workArea.Left
            : Math.Clamp(ToDevicePixel(preferredX), workArea.Left, workArea.Right - width);

        int y = height >= workArea.Height
            ? workArea.Top
            : Math.Clamp(ToDevicePixel(preferredY), workArea.Top, workArea.Bottom - height);

        return (x, y);
    }

    private static int ToDevicePixel(double value) =>
        (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);

    private static Win32.Rect GetMonitorWorkArea(nint monitor) => TryGetInfo(monitor, out var info) ? info.WorkArea : default;

    internal static bool TryGetInfo(nint monitor, out Win32.MonitorInfoEx info)
    {
        info = new Win32.MonitorInfoEx { Size = (uint)sizeof(Win32.MonitorInfoEx) };
        return Win32.GetMonitorInfo(monitor, ref info);
    }

    // What FindDevice looks for and finds, kept on the searching caller's stack.
    private struct DeviceSearch
    {
        public char* Name;
        public int NameLength;
        public Win32.Rect WorkArea;
        public bool Found;
    }
}
