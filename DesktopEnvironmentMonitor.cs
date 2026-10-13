using System.Runtime.InteropServices;

namespace DesktopOverlay.Native;

internal static class DesktopEnvironmentMonitor
{
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    // Shell surfaces that mean "the desktop is what the user is pointing at". Recent Windows 11
    // builds host the desktop/icons in XAML islands and may report an empty class name, so the
    // class list alone is not trustworthy — callers also treat a null hwnd as "desktop".
    private static readonly string[] DesktopWindowClasses =
    [
        "Progman",
        "WorkerW",
        "SHELLDLL_DefView",
        "SysListView32"
    ];

    public static DesktopEnvironmentState Capture()
    {
        var cursor = GetCursorPosition();
        var foreground = NativeMethods.GetForegroundWindow();
        var foregroundClass = GetClassName(foreground);
        var hitWindow = GetHitWindow(cursor);
        var hitWindowClass = GetClassName(hitWindow);
        var monitorBounds = GetMonitorBounds(cursor);
        var isDesktopForeground = IsDesktopLikeWindow(foreground, foregroundClass);
        var isDesktopHit = IsDesktopLikeWindow(hitWindow, hitWindowClass);

        return new DesktopEnvironmentState(
            cursor,
            foreground,
            foregroundClass,
            hitWindow,
            hitWindowClass,
            monitorBounds,
            isDesktopForeground,
            isDesktopHit);
    }

    public static bool IsDesktopLikeWindow(IntPtr hwnd, string className)
    {
        if (hwnd == IntPtr.Zero)
        {
            return true;
        }

        if (DesktopWindowClasses.Contains(className, StringComparer.Ordinal))
        {
            return true;
        }

        var root = NativeMethods.GetAncestor(hwnd, 2);
        if (root != IntPtr.Zero)
        {
            var rootClass = GetClassName(root);
            if (DesktopWindowClasses.Contains(rootClass, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IntPtr GetHitWindow(DesktopPoint point)
    {
        return NativeMethods.WindowFromPoint(new POINT
        {
            X = point.X,
            Y = point.Y
        });
    }

    private static string GetClassName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return string.Empty;
        }

        var buffer = new char[256];
        var length = NativeMethods.GetClassName(hwnd, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : string.Empty;
    }

    private static DesktopPoint GetCursorPosition()
    {
        NativeMethods.GetCursorPos(out var point);
        return new DesktopPoint(point.X, point.Y);
    }

    private static DesktopRect GetMonitorBounds(DesktopPoint point)
    {
        var monitor = NativeMethods.MonitorFromPoint(new POINT
        {
            X = point.X,
            Y = point.Y
        }, MonitorDefaultToNearest);

        if (monitor == IntPtr.Zero)
        {
            return new DesktopRect(0, 0, GetPrimaryScreenSize().Width, GetPrimaryScreenSize().Height);
        }

        var info = new MONITORINFO
        {
            cbSize = Marshal.SizeOf<MONITORINFO>()
        };

        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return new DesktopRect(0, 0, GetPrimaryScreenSize().Width, GetPrimaryScreenSize().Height);
        }

        return new DesktopRect(
            info.rcMonitor.Left,
            info.rcMonitor.Top,
            info.rcMonitor.Right - info.rcMonitor.Left,
            info.rcMonitor.Bottom - info.rcMonitor.Top);
    }

    private static (int Width, int Height) GetPrimaryScreenSize()
    {
        var width = NativeMethods.GetSystemMetrics(SmCxScreen);
        var height = NativeMethods.GetSystemMetrics(SmCyScreen);
        return (width > 0 ? width : 1920, height > 0 ? height : 1080);
    }

    public readonly record struct DesktopEnvironmentState(
        DesktopPoint Cursor,
        IntPtr ForegroundWindow,
        string ForegroundClass,
        IntPtr HitWindow,
        string HitWindowClass,
        DesktopRect MonitorBounds,
        bool IsDesktopLikeForeground,
        bool IsCursorOnDesktop);

    public readonly record struct DesktopPoint(int X, int Y);

    public readonly record struct DesktopRect(int Left, int Top, int Width, int Height)
    {
        public int Right => Left + Width;
        public int Bottom => Top + Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, char[] lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT Point);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    }
}
