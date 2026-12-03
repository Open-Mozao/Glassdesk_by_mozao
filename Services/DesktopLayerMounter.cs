using GlassDesk.Interop;
using GlassDesk.Models;   // DockZMode 统一由 Models.DockSettings 提供，阶段 5 已删除重复枚举
using System.Linq;
using System.Runtime.InteropServices;

namespace GlassDesk.Services;

internal enum DockMountRoute
{
    None,
    ShellDefViewZOrder,    // 规范首选：顶级窗口排到 SHELLDLL_DefView 之后
    DesktopBottomLayer,    // 等价首选：置底到普通窗口带底部，落点即 Progman 之前
    DesktopAboveShell,     // 桌面层：插到 Progman 正上方
    ProgmanChild,          // 规范备选：WS_CHILD + SetParent(Progman)
    CompatBottom           // 兼容模式：仅置底，桌面层判定未通过
}

internal sealed class DockMountReport
{
    public DockZMode ZMode { get; init; }
    public DockMountRoute Route { get; set; } = DockMountRoute.None;
    public bool ProgmanFound { get; set; }
    public bool DefViewFound { get; set; }
    public bool HitTestOk { get; set; }
    public bool ZOrderOk { get; set; }
    public int ZIndex { get; set; } = -1;
    public string Detail { get; set; } = string.Empty;

    public string ToSummary() =>
        $"桌面层{(ZOrderOk ? "已就位" : "待校准")} · 显示{(HitTestOk ? "正常" : "被遮挡")}";

    public static string RouteText(DockMountRoute route) => route switch
    {
        DockMountRoute.ShellDefViewZOrder => "桌面层(DefView 之后)",
        DockMountRoute.DesktopBottomLayer => "桌面层(置底·Progman 之前)",
        DockMountRoute.DesktopAboveShell => "桌面层(Progman 正上方)",
        DockMountRoute.ProgmanChild => "Progman 子窗口",
        DockMountRoute.CompatBottom => "兼容模式(仅置底)",
        _ => "未挂载"
    };
}

/// <summary>
/// 阶段 7A 诊断：只读采集，不改任何挂载决策。
/// 输出 6 项：扩展样式 / 父窗口 / z 序邻居 / 外壳枚举 / 实际分支 / ShowInTaskbar。
/// </summary>
internal static class MountDiagnostics
{
    public static void Dump(string tag, IntPtr hwnd, DockMountRoute route, bool showInTaskbar, string? extra = null)
    {
        if (hwnd == IntPtr.Zero)
        {
            AppLog.Warn($"[挂载诊断/{tag}] 句柄无效");
            return;
        }

        var ex = DockInterop.GetStyle(hwnd, DockInterop.GwlExStyle);
        var style = DockInterop.GetStyle(hwnd, DockInterop.GwlStyle);
        var parent = DockInterop.GetParentWindow(hwnd);
        var progman = DockInterop.FindProgman();
        var (defView, defViewOwner, defViewOwnerClass) = DockInterop.FindShellDefViewAnywhere(progman);
        var workers = DockInterop.FindWorkerWList();
        var dockZ = DockInterop.GetTopLevelZIndex(hwnd);
        var progmanZ = DockInterop.GetTopLevelZIndex(progman);
        var defViewZ = DockInterop.GetTopLevelZIndex(defView);

        AppLog.Info($"[挂载诊断/{tag}] 1) 扩展样式：{DockInterop.DescribeExStyle(ex)}" +
                    $" WS_CHILD={(((style & DockInterop.WsChild) != 0) ? "是" : "否")}");

        AppLog.Info($"[挂载诊断/{tag}] 2) 父窗口 GetParent=0x{parent.ToInt64():X}（{DockInterop.WindowClass(parent)}）→ " +
                    $"{(parent == IntPtr.Zero ? "顶级窗口" : parent == progman ? "Progman 子窗口" : "其它父级")}");

        AppLog.Info($"[挂载诊断/{tag}] 3) z 序：Dock z={dockZ} / Progman z={progmanZ} / DefView(顶级)z={defViewZ} " +
                    $"{DockInterop.DescribeZOrderNeighborhood(hwnd, 3)}");

        AppLog.Info($"[挂载诊断/{tag}] 4) 外壳：Progman=0x{progman.ToInt64():X} " +
                    $"DefView=0x{defView.ToInt64():X}（挂在 {defViewOwnerClass} 0x{defViewOwner.ToInt64():X}）" +
                    $" WorkerW×{workers.Count}=[{string.Join(", ", workers.Select(w => $"0x{w.ToInt64():X}"))}]");

        AppLog.Info($"[挂载诊断/{tag}] 5) 实际分支：{DockMountReport.RouteText(route)}（枚举 {route}）");

        AppLog.Info($"[挂载诊断/{tag}] 6) ShowInTaskbar={showInTaskbar} " +
                    $"可见={DockInterop.IsVisible(hwnd)} 最小化={DockInterop.IsMinimized(hwnd)}" +
                    (extra is null ? string.Empty : $" · {extra}"));
    }
}

/// <summary>
/// 桌面层挂载。
///
/// 26H2 上桌面图标层 SHELLDLL_DefView 是 Progman 的子窗口且铺满整屏，Progman 自身被外壳钉在
/// 普通窗口带的绝对底部。于是“桌面层”的判定不再是“z 序正好差一格”（两者之间常夹着外壳的
/// 不可见 Hidden Window），而是语义判定：
///   ① Dock 位于 Progman 之前（盖住壁纸与图标层，可见）；
///   ② Dock 不是置顶窗口（普通窗口、最大化窗口都能盖住它）。
/// 命中测试只作记录：被设置窗口等普通窗口压住时命中本来就会失败，这是桌面级语义的正常表现。
/// </summary>
internal sealed class DesktopLayerMounter
{
    private bool _styleSaved;
    private long _originalStyle;
    private long _originalExStyle;
    private IntPtr _originalParent;

    private IntPtr _progman;
    private IntPtr _defView;
    private IntPtr _hwnd;
    private bool _showInTaskbar;

    /// <summary>阶段 7A：按需重打一次诊断（Z 序守护 / Win+D 测试都复用这一条）。</summary>
    public void LogDiagnostics(string tag, string? extra = null)
        => MountDiagnostics.Dump(tag, _hwnd, Route, _showInTaskbar, extra);

    public DockZMode ZMode { get; set; } = DockZMode.DesktopLayer;

    public DockMountRoute Route { get; private set; } = DockMountRoute.None;

    public bool IsChildMode { get; private set; }

    public IntPtr ParentHwnd { get; private set; }

    public DockMountReport? LastReport { get; private set; }

    public async Task<DockMountReport> MountAsync(IntPtr hwnd, bool waitForShellReady, bool showInTaskbar = false)
    {
        var report = new DockMountReport { ZMode = ZMode, Route = DockMountRoute.None };
        _hwnd = hwnd;
        _showInTaskbar = showInTaskbar;

        if (hwnd == IntPtr.Zero)
        {
            report.Detail = "窗口句柄无效";
            LastReport = report;
            return report;
        }

        SaveOriginalStyles(hwnd);
        DockInterop.EnsureDockExtendedStyles(hwnd);

        if (ZMode == DockZMode.Topmost)
        {
            // 预留分支：阶段 3 不实现，行为仍按桌面层处理
            TryPlaceBehindDefView(hwnd);
            report.Route = Route;
            report.Detail = "Topmost 分支未实现（阶段 5 评估），当前按桌面层处理";
            report.ProgmanFound = _progman != IntPtr.Zero;
            report.DefViewFound = _defView != IntPtr.Zero;
            report.ZIndex = DockInterop.GetTopLevelZIndex(hwnd);
            LastReport = report;
            return report;
        }

        // 等 Progman 就绪：最多 5 次 × 500ms
        var attempts = waitForShellReady ? 5 : 1;
        for (var i = 0; i < attempts; i++)
        {
            _progman = DockInterop.FindProgman();
            if (_progman != IntPtr.Zero)
            {
                _defView = DockInterop.FindShellDefView(_progman);
                if (_defView != IntPtr.Zero) break;
            }

            if (i < attempts - 1)
                await Task.Delay(500);
        }

        report.ProgmanFound = _progman != IntPtr.Zero;
        report.DefViewFound = _defView != IntPtr.Zero;

        // 阶段 7A 实测结论（保留记录，勿再重试）：
        // WS_CHILD + SetParent(Progman) 能拿到真桌面层（parent=Progman、Win+D 不隐藏），
        // 但 WPF 的 AllowsTransparency 分层子窗口在 Progman 下画不出来（整条 Dock 不显示）。
        // 因此不再走“Progman 子窗口”路线，改为顶级窗口 + 500ms Z 序守护（见 EnsureDesktopLayerZ）。

        // —— 路线 A：置底到普通窗口带的最底部（26H2 落点即 Progman 之前）——
        if (_progman != IntPtr.Zero)
        {
            DockInterop.PlaceAtBottom(hwnd);
            if (VerifyDesktopLayer(hwnd, report))
            {
                report.Route = DockMountRoute.DesktopBottomLayer;
                report.Detail = "置底后落在 Progman 之前：盖住壁纸与桌面图标层，仍被普通窗口盖住";
                Finish(report);
                return report;
            }
        }

        // —— 路线 B：插到 Progman 正上方 ——
        if (_progman != IntPtr.Zero)
        {
            DockInterop.PlaceDirectlyAboveWindow(hwnd, _progman);
            if (VerifyDesktopLayer(hwnd, report))
            {
                report.Route = DockMountRoute.DesktopAboveShell;
                report.Detail = "已插到 Progman 正上方，并通过桌面层语义判定";
                Finish(report);
                return report;
            }
        }

        // —— 路线 C（规范写法，留作实测对照）：顶级窗口排到 SHELLDLL_DefView 之后 ——
        // 说明：SHELLDLL_DefView 是 Progman 的子窗口，把它的句柄当 insertAfter 会被系统当成
        // HWND_TOP，窗口直接跳到最前面（会盖住用户窗口）。桌面层判定会拒绝这条落点。
        if (_defView != IntPtr.Zero)
        {
            TryPlaceBehindDefView(hwnd);
            if (VerifyDesktopLayer(hwnd, report))
            {
                report.Route = DockMountRoute.ShellDefViewZOrder;
                report.Detail = "顶级窗口排在 SHELLDLL_DefView 之后，并通过桌面层语义判定";
                Finish(report);
                return report;
            }
        }

        // —— 路线 D（规范备选）：WS_CHILD + SetParent(Progman) ——
        if (_progman != IntPtr.Zero && _defView != IntPtr.Zero && TryMountAsProgmanChild(hwnd))
        {
            report.Route = DockMountRoute.ProgmanChild;
            report.ZOrderOk = true;
            report.HitTestOk = true;
            report.ZIndex = DockInterop.GetTopLevelZIndex(_progman);
            report.Detail = "已挂为 Progman 子窗口并排在 SHELLDLL_DefView 之后";
            Finish(report);
            return report;
        }

        // —— 兜底：普通无边框窗口置底（兼容模式）——
        RestoreToTopLevel(hwnd);
        DockInterop.PlaceAtBottom(hwnd);

        report.Route = DockMountRoute.CompatBottom;
        report.ZIndex = DockInterop.GetTopLevelZIndex(hwnd);
        report.ZOrderOk = DockInterop.IsDesktopLayerPosition(hwnd, _progman);
        report.HitTestOk = DockInterop.IsTrayReachable(hwnd);
        report.Detail = _progman == IntPtr.Zero
            ? "未找到 Progman，已回落到置底兼容模式"
            : "DefView / 置底 / Progman 上方三条路线均未通过桌面层判定，已回落到置底兼容模式";

        Finish(report, keepRouteFallback: true);
        return report;
    }

    /// <summary>桌面层语义判定：在 Progman 之前（可见）且不是置顶窗口（可被普通窗口盖住）。</summary>
    private bool VerifyDesktopLayer(IntPtr hwnd, DockMountReport report)
    {
        report.ProgmanFound = _progman != IntPtr.Zero;
        report.DefViewFound = _defView != IntPtr.Zero;
        report.ZIndex = DockInterop.GetTopLevelZIndex(hwnd);
        report.ZOrderOk = DockInterop.IsDesktopLayerPosition(hwnd, _progman);
        report.HitTestOk = DockInterop.IsTrayReachable(hwnd);

        return report.ZOrderOk;
    }

    private void Finish(DockMountReport report, bool keepRouteFallback = false)
    {
        if (!keepRouteFallback)
        {
            IsChildMode = report.Route == DockMountRoute.ProgmanChild;
            ParentHwnd = IsChildMode ? _progman : IntPtr.Zero;
        }

        Route = report.Route;
        LastReport = report;
        LogDiagnostics("挂载后", report.Detail);
    }

    private void TryPlaceBehindDefView(IntPtr hwnd)
    {
        if (_defView != IntPtr.Zero)
            DockInterop.PlaceBehindWindow(hwnd, _defView);
    }

    private bool TryMountAsProgmanChild(IntPtr hwnd)
    {
        var style = DockInterop.GetStyle(hwnd, DockInterop.GwlStyle);
        DockInterop.SetStyle(hwnd, DockInterop.GwlStyle, style | DockInterop.WsChild);
        DockInterop.EnsureDockExtendedStyles(hwnd);

        if (!DockInterop.Reparent(hwnd, _progman))
        {
            RestoreToTopLevel(hwnd);
            return false;
        }

        DockInterop.PlaceBehindWindow(hwnd, _defView);

        if (DockInterop.IsTrayReachable(hwnd))
        {
            IsChildMode = true;
            ParentHwnd = _progman;
            return true;
        }

        RestoreToTopLevel(hwnd);
        return false;
    }

    /// <summary>恢复成原始顶级窗口样式（保留 TOOLWINDOW / NOACTIVATE / LAYERED）。</summary>
    private void RestoreToTopLevel(IntPtr hwnd)
    {
        if (!_styleSaved) return;

        if (IsChildMode || DockInterop.GetParentWindow(hwnd) != _originalParent)
            DockInterop.Reparent(hwnd, _originalParent);

        DockInterop.SetStyle(hwnd, DockInterop.GwlStyle, _originalStyle);
        DockInterop.SetStyle(hwnd, DockInterop.GwlExStyle,
            _originalExStyle | DockInterop.WsExToolWindow | DockInterop.WsExNoActivate | DockInterop.WsExLayered);

        IsChildMode = false;
        ParentHwnd = IntPtr.Zero;
    }

    private void SaveOriginalStyles(IntPtr hwnd)
    {
        if (_styleSaved) return;

        _originalStyle = DockInterop.GetStyle(hwnd, DockInterop.GwlStyle);
        _originalExStyle = DockInterop.GetStyle(hwnd, DockInterop.GwlExStyle);
        _originalParent = DockInterop.GetParentWindow(hwnd);
        _styleSaved = true;
    }

    /// <summary>拖动结束 / 桌面重建后重新压层，防止系统在移动窗口时把 z 序重置。</summary>
    public void ReassertDesktopLayer(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        switch (Route)
        {
            case DockMountRoute.ShellDefViewZOrder:
            case DockMountRoute.DesktopBottomLayer:
            case DockMountRoute.DesktopAboveShell:
                _progman = DockInterop.FindProgman();
                _defView = _progman == IntPtr.Zero ? IntPtr.Zero : DockInterop.FindShellDefView(_progman);

                DockInterop.PlaceAtBottom(hwnd);
                if (DockInterop.IsDesktopLayerPosition(hwnd, _progman)) break;

                if (_progman != IntPtr.Zero)
                {
                    DockInterop.PlaceDirectlyAboveWindow(hwnd, _progman);
                    if (DockInterop.IsDesktopLayerPosition(hwnd, _progman)) break;
                }

                if (_defView != IntPtr.Zero)
                {
                    TryPlaceBehindDefView(hwnd);
                    if (DockInterop.IsDesktopLayerPosition(hwnd, _progman)) break;
                }

                DockInterop.PlaceAtBottom(hwnd);
                break;

            case DockMountRoute.ProgmanChild:
                if (_defView != IntPtr.Zero)
                    DockInterop.PlaceBehindWindow(hwnd, _defView);
                break;

            default:
                DockInterop.PlaceAtBottom(hwnd);
                break;
        }

    }

    /// <summary>
    /// 阶段 7A Z 序守护（500ms 一次，轻量）：维护唯一一条不变量——Dock 紧贴 Progman 上方。
    ///
    /// 为什么需要：Win+D / 任务栏“显示桌面”会把桌面层（Progman + SHELLDLL_DefView）抬到 z 序最上面，
    /// Dock 作为“普通窗口带最底部”的窗口被压到桌面之下，于是“消失”（API 里仍 visible、未 iconic）。
    /// 桌面放下后，Dock 又会停在桌面原来所在的高位，变成盖住普通窗口。
    ///
    /// 所以判据不是状态机，而是间距：progZ - dockZ ∈ [1,3] 即为正确落点。
    ///   · 桌面被抬起（间距 ≤ 0，Dock 在桌面之下）→ 插回桌面正上方；
    ///   · 桌面放下（间距远大于 3，Dock 漂浮在高位）→ 也压回桌面正上方。
    /// 间距在“上方插入/关闭窗口”时对两者同步偏移，因此不会来回抖。
    ///
    /// 只做一次判定 + 最多一次 SetWindowPos；不搬位置、不激活、不置顶。
    /// </summary>
    public bool EnsureDesktopLayerZ(IntPtr hwnd, out string note)
    {
        note = string.Empty;
        if (hwnd == IntPtr.Zero) return false;
        if (Route is DockMountRoute.ProgmanChild) return false;   // 子窗口模式不参与顶级 z 序

        var progman = DockInterop.FindProgman();
        if (progman == IntPtr.Zero) return false;

        var dockZ = DockInterop.GetTopLevelZIndex(hwnd);
        var progZ = DockInterop.GetTopLevelZIndex(progman);
        if (dockZ < 0 || progZ < 0) return false;

        var gap = progZ - dockZ;                    // >0 表示 Dock 在 Progman 之上
        if (gap >= 1 && gap <= 3) return false;     // 正常桌面层落点（中间可能夹着外壳的 Hidden Window）

        var before = dockZ;
        var wasBuried = gap <= 0;                   // Dock 被桌面压住 = 桌面被抬起过

        DockInterop.PlaceDirectlyAboveWindow(hwnd, progman);

        // 必须重测：插入一格后 Progman 自身序号会下移，拿旧序号校验会误判为失败
        var after = DockInterop.GetTopLevelZIndex(hwnd);
        var progAfter = DockInterop.GetTopLevelZIndex(progman);

        if (after >= 0 && progAfter >= 0 && after < progAfter)
        {
            note = wasBuried
                ? $"桌面被抬起后 Dock 落到桌面之下（Dock z={before} ≥ Progman z={progZ}），已插回桌面上方（z={after} < Progman z={progAfter}）"
                : $"Dock 漂浮在桌面之上（Dock z={before}，Progman z={progZ}，间距 {gap}），已压回桌面正上方（z={after} < Progman z={progAfter}）";
            return true;
        }

        DockInterop.PlaceAtBottom(hwnd);
        note = $"重排失败，已退回置底（z={before}→{DockInterop.GetTopLevelZIndex(hwnd)}，Progman z={DockInterop.GetTopLevelZIndex(progman)}）";
        return true;
    }

    /// <summary>退出时恢复窗口样式，避免留下被改坏的状态。</summary>
    public void Unmount(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !_styleSaved) return;
        RestoreToTopLevel(hwnd);
    }
}





