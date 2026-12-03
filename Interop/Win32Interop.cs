using System.Runtime.InteropServices;

namespace GlassDesk.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct PointInt32
{
    public int X;
    public int Y;

    public PointInt32(int x, int y)
    {
        X = x;
        Y = y;
    }
}

/// <summary>WM_GETMINMAXINFO 的参数结构，用于修正最大化时的窗口边界。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MinMaxInfo
{
    public PointInt32 Reserved;
    public PointInt32 MaxSize;
    public PointInt32 MaxPosition;
    public PointInt32 MinTrackSize;
    public PointInt32 MaxTrackSize;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RectInt32
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MonitorInfo
{
    public int Size;
    public RectInt32 Monitor;
    public RectInt32 WorkArea;
    public uint Flags;
}

internal static class Win32Interop
{
    public const uint MonitorDefaultToNearest = 0x00000002;

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RectInt32 rect);

    public static IntPtr GetNearestMonitor(IntPtr hwnd) => MonitorFromWindow(hwnd, MonitorDefaultToNearest);

    public static bool TryGetMonitorInfo(IntPtr monitor, ref MonitorInfo info)
        => monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info);

    public static bool TryGetWindowRect(IntPtr hwnd, out RectInt32 rect)
        => GetWindowRect(hwnd, out rect);
}
