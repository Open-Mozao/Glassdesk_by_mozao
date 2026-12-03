using System.Runtime.InteropServices;

namespace GlassDesk.Services;

/// <summary>
/// 显示器刷新率读取（阶段 8 第 1 项）。
///
/// 说明：WPF 的 CompositionTarget.Rendering 跟随显示器合成时钟，60Hz 屏幕上最多也就 60fps，
/// 高性能模式解除的是“为省电加的节流”，不是突破硬件刷新率。所以面板必须如实显示硬件上限。
/// </summary>
internal static class DisplayInfo
{    private const int EnumCurrentSettings = -1;
    private const int VRefresh = 20;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public ushort SpecVersion;
        public ushort DriverVersion;
        public ushort Size;
        public ushort DriverExtra;
        public uint Fields;
        public int PositionX;
        public int PositionY;
        public uint DisplayOrientation;
        public uint DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TrueTypeOption;
        public short Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel;
        public uint PelsWidth;
        public uint PelsHeight;
        public uint DisplayFlags;
        public uint DisplayFrequency;
        public uint IcmMethod;
        public uint IcmIntent;
        public uint MediaType;
        public uint DitherType;
        public uint Reserved1;
        public uint Reserved2;
        public uint PanningWidth;
        public uint PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DevMode devMode);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDCW(string? driver, string? device, string? output, IntPtr initData);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int index);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    /// <summary>读取指定窗口所在显示器的当前刷新率；失败返回 0。</summary>
    public static int GetRefreshRate(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            var device = GetMonitorDeviceName(hwnd);
            if (!string.IsNullOrEmpty(device))
            {
                var byMonitor = ReadRefreshRate(device);
                if (byMonitor > 0) return byMonitor;
            }
        }

        var primary = ReadRefreshRate(null);
        return primary > 0 ? primary : ReadRefreshRateByDeviceCaps();
    }

    private static string? GetMonitorDeviceName(IntPtr hwnd)
    {
        try
        {
            var monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (monitor == IntPtr.Zero) return null;

            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            return GetMonitorInfoW(monitor, ref info) ? info.DeviceName : null;
        }
        catch
        {
            return null;
        }
    }

    private static int ReadRefreshRate(string? deviceName)
    {
        try
        {
            var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
            if (!EnumDisplaySettingsW(deviceName, EnumCurrentSettings, ref mode))
                return 0;

            return mode.DisplayFrequency is >= 1 and <= 480 ? (int)mode.DisplayFrequency : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>EnumDisplaySettings 失败时的兜底：屏幕 DC 的 VREFRESH。</summary>
    private static int ReadRefreshRateByDeviceCaps()
    {
        IntPtr hdc = IntPtr.Zero;
        try
        {
            hdc = CreateDCW("DISPLAY", null, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) return 0;

            var hz = GetDeviceCaps(hdc, VRefresh);
            return hz is >= 1 and <= 480 ? hz : 0;
        }
        catch
        {
            return 0;
        }
        finally
        {
            if (hdc != IntPtr.Zero) DeleteDC(hdc);
        }
    }
}
