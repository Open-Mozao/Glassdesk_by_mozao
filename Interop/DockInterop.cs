using System.Runtime.InteropServices;

namespace GlassDesk.Interop;

/// <summary>Dock 专用 Win32 封装：窗口样式、z 序、显示器、鼠标与坐标转换。</summary>
internal static class DockInterop
{
    public const int GwlStyle = -16;
    public const int GwlExStyle = -20;

    public const long WsChild = 0x40000000L;
    public const long WsExToolWindow = 0x00000080L;
    public const long WsExNoActivate = 0x08000000L;
    public const long WsExLayered = 0x00080000L;
    public const long WsExTopmost = 0x00000008L;

    public const uint LwaAlpha = 0x00000002;

    public static readonly IntPtr HwndBottom = new(1);
    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;
    public const uint SwpShowWindow = 0x0040;

    private const uint GwChild = 5;
    private const uint GwHwndNext = 2;
    private const uint GwHwndPrev = 3;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrNative(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtrNative(IntPtr hWnd, int nIndex, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowW(string? className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisibleNative(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(PointInt32 point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointInt32 point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr hWnd, ref PointInt32 point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RectInt32 rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(PointInt32 point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    // ---- 诊断（阶段 7A：只读，不参与任何决策） ----

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, System.Text.StringBuilder name, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder text, int max);

    [DllImport("user32.dll", EntryPoint = "IsIconic")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconicNative(IntPtr hWnd);

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    public static string WindowClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "(null)";
        var sb = new System.Text.StringBuilder(256);
        GetClassNameW(hwnd, sb, sb.Capacity);
        return sb.Length == 0 ? "(无类名)" : sb.ToString();
    }

    public static string WindowTitle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "(null)";
        var sb = new System.Text.StringBuilder(256);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool IsVisible(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindowVisibleNative(hwnd);

    public static bool IsMinimized(IntPtr hwnd) => hwnd != IntPtr.Zero && IsIconicNative(hwnd);

    /// <summary>z 序里的前一个（更靠上、压着它的那个）。</summary>
    public static IntPtr PrevWindow(IntPtr hwnd) => hwnd == IntPtr.Zero ? IntPtr.Zero : GetWindow(hwnd, GwHwndPrev);

    /// <summary>z 序里的后一个（更靠下、被它压着的那个）。</summary>
    public static IntPtr NextWindow(IntPtr hwnd) => hwnd == IntPtr.Zero ? IntPtr.Zero : GetWindow(hwnd, GwHwndNext);

    /// <summary>把扩展样式翻译成可读的位名（诊断用）。</summary>
    public static string DescribeExStyle(long ex)
    {
        var parts = new List<string>();
        if ((ex & 0x00000080L) != 0) parts.Add("TOOLWINDOW");
        if ((ex & 0x08000000L) != 0) parts.Add("NOACTIVATE");
        if ((ex & 0x00080000L) != 0) parts.Add("LAYERED");
        if ((ex & 0x00000008L) != 0) parts.Add("TOPMOST");
        if ((ex & 0x00000020L) != 0) parts.Add("TRANSPARENT");
        if ((ex & 0x00040000L) != 0) parts.Add("APPWINDOW");
        if ((ex & 0x00000100L) != 0) parts.Add("WINDOWEDGE");
        parts.Add($"raw=0x{ex:X8}");
        return string.Join("|", parts);
    }

    /// <summary>SHELLDLL_DefView 的实际父级归属：挂在 Progman 下，还是挂在某个 WorkerW 下。</summary>
    public static (IntPtr defView, IntPtr owner, string ownerClass) FindShellDefViewAnywhere(IntPtr progman)
    {
        var direct = FindShellDefView(progman);
        if (direct != IntPtr.Zero)
            return (direct, progman, "Progman");

        foreach (var worker in FindWorkerWList())
        {
            var found = FindWindowExW(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (found != IntPtr.Zero)
                return (found, worker, "WorkerW");
        }

        return (IntPtr.Zero, IntPtr.Zero, "未找到");
    }

    /// <summary>枚举所有 WorkerW（Win+D 用的“显示桌面”层可能就在其中）。</summary>
    public static List<IntPtr> FindWorkerWList()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (WindowClass(h) == "WorkerW") list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>打印某窗口前/后各 n 个顶级窗口，用于判断它到底在桌面层之上还是之下。</summary>
    public static string DescribeZOrderNeighborhood(IntPtr hwnd, int n = 3)
    {
        if (hwnd == IntPtr.Zero) return "句柄无效";

        var above = new List<string>();
        var cursor = PrevWindow(hwnd);
        for (var i = 0; i < n && cursor != IntPtr.Zero; i++)
        {
            above.Add($"{WindowClass(cursor)}「{Trim(WindowTitle(cursor))}」");
            cursor = PrevWindow(cursor);
        }

        var below = new List<string>();
        cursor = NextWindow(hwnd);
        for (var i = 0; i < n && cursor != IntPtr.Zero; i++)
        {
            below.Add($"{WindowClass(cursor)}「{Trim(WindowTitle(cursor))}」");
            cursor = NextWindow(cursor);
        }

        return $"上{above.Count}=[{(above.Count == 0 ? "无" : string.Join(" ; ", above))}] " +
               $"下{below.Count}=[{(below.Count == 0 ? "无" : string.Join(" ; ", below))}]";
    }

    private static string Trim(string text)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= 28 ? text : text[..28] + "…";
    }

    // ---- 样式 ----

    public static long GetStyle(IntPtr hwnd, int index) => (long)GetWindowLongPtrNative(hwnd, index);

    public static void SetStyle(IntPtr hwnd, int index, long value)
        => SetWindowLongPtrNative(hwnd, index, new IntPtr(value));

    /// <summary>补 TOOLWINDOW / NOACTIVATE / LAYERED（不动其它既有位）。</summary>
    public static long EnsureDockExtendedStyles(IntPtr hwnd)
    {
        var ex = GetStyle(hwnd, GwlExStyle);
        var wanted = ex | WsExToolWindow | WsExNoActivate | WsExLayered;
        if (wanted != ex)
            SetStyle(hwnd, GwlExStyle, wanted);
        return wanted;
    }

    // ---- 桌面层 ----

    public static IntPtr FindProgman() => FindWindowW("Progman", null);

    public static IntPtr FindShellDefView(IntPtr progman)
        => progman == IntPtr.Zero ? IntPtr.Zero : FindWindowExW(progman, IntPtr.Zero, "SHELLDLL_DefView", null);

    /// <summary>把窗口压到某个窗口之后（z 序更低）；不动位置与尺寸。</summary>
    public static bool PlaceBehindWindow(IntPtr hwnd, IntPtr insertAfter)
        => SetWindowPos(hwnd, insertAfter, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    /// <summary>某个窗口在 z 序里的前一个窗口（即“正压着它”的那个）；没有则返回 0。</summary>
    public static IntPtr GetPreviousWindow(IntPtr hwnd) => GetWindow(hwnd, GwHwndPrev);

    /// <summary>把窗口插到 Progman 的正上方：盖住壁纸，但仍被所有普通窗口盖住。</summary>
    public static bool PlaceDirectlyAboveWindow(IntPtr hwnd, IntPtr anchor)
    {
        var previous = GetPreviousWindow(anchor);
        return SetWindowPos(hwnd, previous, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    public static bool PlaceAtBottom(IntPtr hwnd)
        => SetWindowPos(hwnd, HwndBottom, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    public static bool MoveTo(IntPtr hwnd, int x, int y)
        => SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);

    /// <summary>窗口是否是置顶窗口（置顶会脱离“桌面级”语义）。</summary>
    public static bool IsTopmost(IntPtr hwnd)
        => hwnd != IntPtr.Zero && (GetStyle(hwnd, GwlExStyle) & WsExTopmost) != 0;

    /// <summary>
    /// 桌面层基本判定：Dock 位于 Progman 之前（盖住壁纸与桌面图标层、可见），且不是置顶窗口。
    ///
    /// 为什么不再要求“和 Progman 之间不能有其它窗口”：
    /// ① 26H2 上 Progman 与普通窗口带之间常夹着外壳的不可见 Hidden Window；
    /// ② 用户把浏览器最小化后，窗口仍是 WS_VISIBLE（rect 在 -32000），会落在两者中间；
    /// ③ 置底（HWND_BOTTOM）的落点本身就在普通窗口带的最底部，Progman 之前，语义已经正确。
    /// 另外不能只判 index &lt; progmanIndex：SetWindowPos 传子窗口（DefView）作 insertAfter 时
    /// 系统会当成 HWND_TOP，窗口会跳到最前面（历史上就是这样被骗过的），所以置底路线单独走。
    /// </summary>
    public static bool IsDesktopLayerPosition(IntPtr hwnd, IntPtr progman)
    {
        if (hwnd == IntPtr.Zero || progman == IntPtr.Zero) return false;
        if (IsTopmost(hwnd)) return false;

        var desktopIndex = GetTopLevelZIndex(progman);
        var index = GetTopLevelZIndex(hwnd);
        return desktopIndex > 0 && index > 0 && index < desktopIndex;
    }

    /// <summary>
    /// 托盘带采样命中测试：窗口上半部是放大预留的完全透明区，逐像素 alpha 下它对 WindowFromPoint
    /// 是穿透的，因此只在托盘所在的下部横向采样，任一采样点命中自己就算“可点”。
    /// </summary>
    public static bool IsTrayHitTestable(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (!GetWindowRect(hwnd, out var rect)) return false;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return false;

        var xFractions = new[] { 0.2, 0.35, 0.5, 0.65, 0.8 };
        var yFractions = new[] { 0.88, 0.94 };

        foreach (var fy in yFractions)
        {
            foreach (var fx in xFractions)
            {
                var point = new PointInt32(
                    rect.Left + (int)(width * fx),
                    rect.Top + (int)(height * fy));

                var hit = WindowFromPoint(point);
                if (hit == hwnd) return true;
                if (hit != IntPtr.Zero && GetParent(hit) == hwnd) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 托盘是否“可达”：托盘带采样命中自己，或者被前置的普通窗口盖住（桌面层语义下这是正常情形，
    /// 窗口一挪开就能点）。
    /// </summary>
    public static bool IsTrayReachable(IntPtr hwnd)
    {
        if (IsTrayHitTestable(hwnd)) return true;
        if (!GetWindowRect(hwnd, out var rect)) return false;

        var index = GetTopLevelZIndex(hwnd);
        if (index <= 0) return false;

        var current = GetWindow(GetDesktopWindow(), GwChild);
        var walk = 0;
        while (current != IntPtr.Zero && walk < index)
        {
            if (IsWindowVisibleNative(current) && GetWindowRect(current, out var other))
            {
                var overlaps = other.Right > rect.Left && other.Left < rect.Right &&
                               other.Bottom > rect.Top && other.Top < rect.Bottom;
                if (overlaps) return true;
            }

            current = GetWindow(current, GwHwndNext);
            walk++;
        }

        return false;
    }

    /// <summary>顶级窗口在桌面 z 序中的序号（0 = 最上层）；找不到返回 -1。</summary>
    public static int GetTopLevelZIndex(IntPtr hwnd)
    {
        var desktop = GetDesktopWindow();
        var current = GetWindow(desktop, GwChild);
        var index = 0;
        while (current != IntPtr.Zero)
        {
            if (current == hwnd) return index;
            current = GetWindow(current, GwHwndNext);
            index++;
            if (index > 5000) break;
        }
        return -1;
    }

    public static bool Reparent(IntPtr hwnd, IntPtr newParent) => SetParent(hwnd, newParent) != IntPtr.Zero;

    public static IntPtr GetParentWindow(IntPtr hwnd) => GetParent(hwnd);

    // ---- 坐标 / 鼠标 ----

    public static PointInt32 GetCursorPosition()
    {
        GetCursorPos(out var point);
        return point;
    }

    public static PointInt32 ScreenToClientPoint(IntPtr hwnd, PointInt32 screenPoint)
    {
        ScreenToClient(hwnd, ref screenPoint);
        return screenPoint;
    }

    public static RectInt32 GetWindowRectSafe(IntPtr hwnd)
    {
        GetWindowRect(hwnd, out var rect);
        return rect;
    }

    // ---- 显示器 ----

    public static MonitorInfoEx GetMonitorForPoint(int x, int y)
        => DescribeMonitor(MonitorFromPoint(new PointInt32(x, y), MonitorDefaultToNearest));

    public static MonitorInfoEx GetPrimaryMonitor()
        => DescribeMonitor(MonitorFromPoint(new PointInt32(0, 0), MonitorDefaultToPrimary));

    private static MonitorInfoEx DescribeMonitor(IntPtr monitor)
    {
        var info = new MonitorInfoEx
        {
            Size = Marshal.SizeOf<MonitorInfoEx>(),
            DeviceName = string.Empty
        };

        if (monitor != IntPtr.Zero)
            GetMonitorInfoW(monitor, ref info);

        return info;
    }

    public static int WorkWidth(MonitorInfoEx info) => info.WorkArea.Right - info.WorkArea.Left;

    public static int RectWidth(RectInt32 rect) => rect.Right - rect.Left;

    public static int RectHeight(RectInt32 rect) => rect.Bottom - rect.Top;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct MonitorInfoEx
{
    public int Size;
    public RectInt32 Monitor;
    public RectInt32 WorkArea;
    public uint Flags;

    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
    public string DeviceName;
}
