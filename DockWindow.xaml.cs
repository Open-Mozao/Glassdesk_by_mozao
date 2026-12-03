using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassDesk.Controls;
using GlassDesk.Interop;
using GlassDesk.Models;
using GlassDesk.Services;

namespace GlassDesk;

/// <summary>
/// 桌面级 Dock 长条应用栏（阶段 4：毛玻璃托盘 + 反光 + 距离放大）。
/// 布局全部走 Canvas 绝对定位；放大只改 ScaleTransform 与 Canvas.Left。
/// </summary>
public partial class DockWindow : Window
{
    // —— 尺寸规则（DIP）——
    // 顶部透明预留必须按 Smax 上限计算，否则用户把倍率拉满时最大图标会被窗口裁掉
    private const double ReserveScaleCap = 2.0;
    private const double TopPadding = 8;
    private const double BottomPadding = 10;
    private const double SideMargin = 6;

    // —— 交互阈值 ——
    private const double ClickDragThreshold = 4;   // 超过 4px 才算拖动
    private const double SnapDistance = 24;        // 距工作区边缘 <24px 吸附
    private const double SnapMargin = 12;          // 吸附后保留 12px

    // —— 窗口消息 ——
    private const int WmSettingChange = 0x001A;
    private const int WmDisplayChange = 0x007E;
    private const int WmDpiChanged = 0x02E0;
    private const int WmNcHitTest = 0x0084;
    private const int SettingChangeDesktop = 0x2A;

    private readonly Workspace _workspace;
    private DockSettings _settings;
    private readonly GlobalSettings _global;
    private readonly DesktopLayerMounter _mounter = new();
    private readonly List<IconItem> _icons = new();

    private HwndSource? _source;
    private Collection? _collection;
    private CollectionGroup? _group;

    // 位置（物理像素 / 屏幕坐标）
    private int _screenX;
    private int _screenY;
    private bool _hasExplicitPosition;
    private double _layoutWidth;
    private double _layoutHeight;
    private string _mountSummary = "等待桌面层挂载…";
    private int _mountSequence;

    // 拖动状态
    private bool _dragPending;
    private bool _isDragging;
    private bool _pressMoved;          // 锁定态下也记录“按后位移超过阈值”，用于取消点击（不移动窗口）
    private IconItem? _pressIcon;             // 拖动期间暂停放大（阶段 4 的 Rendering 回调据此短路）
    private RectInt32 _dragStartRect;
    private PointInt32 _dragStartCursor;
    private Point _dragStartPoint;

    // 图标点击状态
    private bool _iconPressed;
    private Point _iconPressPoint;

    // —— 阶段 8：点击弹跳 / 启动失败提示 ——
    private const double JumpDurationMs = 300;     // 与 IconItem.JumpDurationMs 保持一致（Q 弹曲线 0/100/200/300ms）
    private const double ToastWidthGuess = 240;    // 提示条大致宽度，只用于它相对图标的居中偏移
    private DispatcherTimer? _launchToastTimer;

    // —— 阶段 4：材质 / 反光 / 距离放大 ——
    private ImageSource? _noiseTile;

    private double _trayLeftDip;
    private double _trayTopDip;
    private double _trayWidthDip;
    private double _trayHeightDip;
    private double _trayCornerDip;
    private double _baseIconStartX;

    private readonly List<ReflectionVisual> _reflections = new();
    private readonly List<double> _baseCenters = new();


    private double _pointerX = double.NegativeInfinity;
    private bool _pointerInside;
    private double _zoomAmplitude;              // 1 → 放大生效；0 → 完全回落
    private bool _renderingHooked;
    private long _lastFrameTimestamp;
    private long _lastMoveTimestamp;
    private bool _fastScaling;
    // —— 阶段 8：高性能模式 ——
    private const double MinFrameDelta = 1.0 / 240.0;    // 实际帧间隔钳制下界
    private const double MaxFrameDelta = 1.0 / 30.0;     // 实际帧间隔钳制上界
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private bool _highRefreshActive;                     // 是否真的在常驻渲染
    private bool _perfDowgraded;                        // 自动降档后等待鼠标重新进入
    private bool _settleLogged;                          // 收敛日志只写一次，避免常驻渲染刷屏
    private bool _windowActive = true;
    private long _lastPointerInsideTimestamp;
    private readonly List<TimeSpan> _frameTimes = new(); // 滑动窗口 FPS 采样

    private const double ReturnDuration = 0.18;   // 鼠标离开后 180ms 内缓动回落
    private const double FastScalingWindow = 0.20; // 静止 200ms 后恢复高质量

    // —— 阶段 6：弹簧放大（scale 与 Left 各一条弹簧，Left 阻尼更高以防图标互相穿插） ——
    private double[] _scalePos = Array.Empty<double>();
    private double[] _scaleVel = Array.Empty<double>();
    private double[] _leftPos = Array.Empty<double>();
    private double[] _leftVel = Array.Empty<double>();
    private double[] _targetScale = Array.Empty<double>();
    private double[] _targetLeft = Array.Empty<double>();
    private double[] _prevTargetScale = Array.Empty<double>();
    private double[] _prevTargetLeft = Array.Empty<double>();

    private const double SpringStiffness = 350.0;   // 刚度（mass = 1）
    private const double LeftDamping = 38.0;        // Left 接近临界阻尼，推开时不互相穿透
    private const double FixedStep = 1.0 / 60.0;    // 固定步长积分，避免帧率波动导致物理不稳
    private double _springAccumulator;

    // —— 阶段 6：白条逐层排查（GLASSDESK_DEBUG_LAYERS=1 时把三层分别染成红/绿/蓝） ——
    private readonly bool _debugLayers = Services.DebugFlags.Layers;
    private Border? _debugReflectionBox;

    // —— 诊断：GLASSDESK_FPS=1 时每秒写一行 fps 到日志（用于验收，不参与日常渲染） ——
    private readonly bool _fpsLogEnabled = Services.DebugFlags.Fps;
    private int _fpsFrames;
    private long _fpsWindowStart = Stopwatch.GetTimestamp();

    // —— 诊断：overshoot 峰值（验收用，日志里给出 scale/Left 的回弹幅度） ——
    private double _peakScaleOvershoot;
    private double _peakLeftOvershoot;

    public DockWindow(Workspace workspace)
    {
        InitializeComponent();

        _workspace = workspace;
        _settings = workspace.ActiveCollection?.Settings ?? workspace.Dock;
        _global = workspace.Global;

        TrayMenu.DataContext = _settings;

        _settings.PropertyChanged += OnSettingsChanged;
        _global.PropertyChanged += OnGlobalChanged;
        _workspace.PropertyChanged += OnWorkspaceChanged;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    /// <summary>切换活动分组时，DockWindow 重新绑定该分组的 Settings 和 Items。</summary>
    private void AttachSettings(DockSettings settings)
    {
        if (ReferenceEquals(_settings, settings))
            return;

        _settings.PropertyChanged -= OnSettingsChanged;
        _settings = settings;
        TrayMenu.DataContext = _settings;
        _settings.PropertyChanged += OnSettingsChanged;
    }

    /// <summary>挂载结果（设置中心显示，便于验收时读出路线）。</summary>
    public string MountSummary => _mountSummary;

    public event Action<string>? MountSummaryChanged;

    public bool IsDragging => _isDragging;

    // ———————————————————— 生命周期 ————————————————————

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _source = (HwndSource?)PresentationSource.FromVisual(this);
        if (_source is null) return;

        _source.AddHook(WndProc);

        if (_source.CompositionTarget is { } target)
            target.BackgroundColor = Colors.Transparent;
    }

    /// <summary>诊断：向上找最近的 IconItem。</summary>
    private static IconItem? FindAncestorIcon(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is IconItem icon) return icon;
            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : null;
        }

        return null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 诊断：任何左键按下都记录命中元素（排查“托盘空白区拖不动”这类命中问题）
        RootGrid.PreviewMouseLeftButtonDown += (_, args) =>
        {
            var pt = args.GetPosition(this);
            var trayOrigin = Tray.TranslatePoint(new Point(0, 0), this);
            var src = args.OriginalSource as FrameworkElement;
            var iconHit = src is null ? null : FindAncestorIcon(src);
            var iconInfo = iconHit is null
                ? "无图标"
                : $"图标#{_icons.IndexOf(iconHit)} left={Canvas.GetLeft(iconHit):F0} top={Canvas.GetTop(iconHit):F0} w={iconHit.Width:F0} scale={iconHit.ScaleTransform.ScaleX:F3}";
            AppLog.Info($"点击命中：{iconInfo} 窗口内=({pt.X:F0},{pt.Y:F0})DIP 托盘原点=({trayOrigin.X:F0},{trayOrigin.Y:F0}) 尺寸=({Tray.ActualWidth:F0}x{Tray.ActualHeight:F0})");
            ClickTrace.Log($"MOUSE_DOWN(preview) src={(src?.GetType().Name ?? "null")} {iconInfo} localDIP=({pt.X:F1},{pt.Y:F1}) locked={_settings.IsPositionLocked}");
        };

        RootGrid.PreviewMouseLeftButtonUp += (_, args) =>
        {
            var pt = args.GetPosition(this);
            var src = args.OriginalSource as FrameworkElement;
            var iconHit = src is null ? null : FindAncestorIcon(src);
            ClickTrace.Log($"MOUSE_UP(preview) src={(src?.GetType().Name ?? "null")} icon={(iconHit?.Item?.DisplayName ?? "none")} localDIP=({pt.X:F1},{pt.Y:F1})");
        };

        // 启动流水线：布局 → 恢复位置 → 挂载桌面层 → 建托盘窗口 → 首次反光/放大
        // 托盘窗口必须在主窗口挂载之后才创建（阶段 4 的独立窗口架构要求）
        _ = StartAsync();
    }

    private Task? _startTask;

    /// <summary>
    /// 启动恢复顺序（阶段 5 固定口径，App 会 await 它）。
    /// Loaded 与 App 会各调一次，这里用同一个 Task 去重，避免两套“位置→挂载→托盘”并发执行。
    /// </summary>
    public Task StartAsync() => _startTask ??= StartCoreAsync();

    private async Task StartCoreAsync()
    {
        AttachSettings(_workspace.Dock);
        AttachGroup(_workspace.SelectedGroup);
        AttachCollection(_workspace.ActiveCollection);

        RebuildIcons();
        ApplyLayout(keepAnchors: false);

        // 等一帧让窗口矩形落定，再自校准“物理像素 / DIP”比例
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);

        RefreshWindowScaleFrom(_layoutWidth);
        RestorePositionOrDefault();
        ClampPositionToWorkArea();
        SavePlacement();                 // 把恢复后的真实位置记下来，后续持久化用它

        var mounted = await MountAsync(waitForShellReady: true);
        if (!mounted)
        {
            AppLog.Warn("首次挂载失败，1.5s 后重试一次");
            await Task.Delay(1500);
            await MountAsync(waitForShellReady: true);
        }

        StartZGuard();      // 阶段 7A：Win+D / 显示桌面 后把 Dock 从桌面底下捞回来

        // 模拟玻璃完全由 DockWindow 自己绘制，不再创建独立的托盘窗口
        EnsureTrayMaterial();

        RefreshReflections();
        ApplyMagnification();

        if (_settings.IsEntryEffectEnabled)
            PlayEntryEffect();

        _startupCompleted = true;

        // 阶段 8：读显示器刷新率（EnumDisplaySettings），并按配置决定是否进入 HighRefresh
        ApplyDisplayRefreshRate();
        SyncPerformanceMode();
        PublishStatus();

        AppLog.Info($"Dock 启动完成：挂载={_mountSummary} · 位置=({_screenX},{_screenY}) · scale={WindowScale:F2}");
    }

    private bool _startupCompleted;

    // ———————————————————— 阶段 7A：桌面层 Z 序守护（500ms，轻量） ————————————————————

    private DispatcherTimer? _zGuardTimer;
    private int _zGuardRemounts;
    private int _zGuardTicks;

    private void StartZGuard()
    {
        if (_zGuardTimer is not null) return;

        _zGuardTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)      // 方案上限：500ms 一次，不做高频轮询
        };

        _zGuardTimer.Tick += (_, _) =>
        {
            if (_source is null) return;

            try
            {
                _zGuardTicks++;
                if (_zGuardTicks % 120 == 0)     // 约 60s 一次心跳，只证明守护在跑，不刷日志
                    AppLog.Info($"[Z守护] 心跳#{_zGuardTicks} dockZ={Interop.DockInterop.GetTopLevelZIndex(_source.Handle)} " +
                                $"progmanZ={Interop.DockInterop.GetTopLevelZIndex(Interop.DockInterop.FindProgman())} route={_mounter.Route}");

                if (_mounter.EnsureDesktopLayerZ(_source.Handle, out var note))
                {
                    _zGuardRemounts++;
                    AppLog.Info($"[Z守护] {note}（累计重排 #{_zGuardRemounts}）");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"[Z守护] 检查失败：{ex.Message}");
            }
        };

        _zGuardTimer.Start();
        AppLog.Info("[Z守护] 已启动（500ms 检查一次；Dock 与 Progman 间距不在 1~3 时才重排，含 Win+D 被压到桌面之下和桌面放下后漂浮过高两种情况）");
    }

    private void StopZGuard()
    {
        _zGuardTimer?.Stop();
        _zGuardTimer = null;
    }

    /// <summary>入场特效：整条 Dock 一次性 220ms 淡入 + 轻微上浮，不做逐帧动画循环。</summary>
    private void PlayEntryEffect()
    {
        RootGrid.Opacity = 0;
        RootGrid.RenderTransform = new TranslateTransform(0, 8);

        var opacity = new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
        };
        var move = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
        };

        RootGrid.BeginAnimation(OpacityProperty, opacity);
        ((TranslateTransform)RootGrid.RenderTransform).BeginAnimation(TranslateTransform.YProperty, move);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SavePlacement();

        StopZGuard();
        StopMagnification();

        // 释放所有位图缓存与反光位图引用，避免 GDI/位图句柄随进程残留
        foreach (var icon in _icons)
            icon.SetCached(false);

        foreach (var visual in _reflections)
        {
            if (visual.Element is Image image)
                image.Source = null;
            ReflectionLayer.Children.Remove(visual.Element);
        }
        _reflections.Clear();

        _noiseTile = null;
        _flowTimer?.Stop();

        if (_source is not null)
        {
            _mounter.Unmount(_source.Handle);
            _source.RemoveHook(WndProc);
        }
    }

    // ———————————————————— 挂载 & 消息 ————————————————————

    private async Task<bool> MountAsync(bool waitForShellReady)
    {
        if (_source is null) return false;

        try
        {
            var report = await _mounter.MountAsync(_source.Handle, waitForShellReady, ShowInTaskbar);
            _mountSequence++;
            _mountPart = $"#{_mountSequence} {report.ToSummary()}";
            PublishStatus();

            return true;
        }
        catch (Exception ex)
        {
            _mountSequence++;
            _mountPart = $"#{_mountSequence} 挂载失败：{ex.Message}";
            PublishStatus();
            AppLog.Warn($"桌面层挂载失败：{ex.Message}");
            return false;
        }
    }

    private string _mountPart = "未挂载";

    /// <summary>状态行：只显示用户能理解的挂载结果。</summary>
    private void PublishStatus()
        => SetMountSummary(_mountPart);

    private void SetMountSummary(string text)
    {
        _mountSummary = text;
        MountSummaryChanged?.Invoke(text);
    }



    private long _lastRemountTimestamp;

    private async Task RemountAfterShellRestartAsync()
    {
        // Explorer 重建桌面后，Progman / DefView 句柄变化：主窗口重挂载 + 托盘窗口重新定位 + Z 序重压，三件一起做
        // WM_SETTINGCHANGE 会连发两次（桌面重建 + 主题变更），这里 2s 去重，避免重复挂载把 z 序来回拨。
        var stamp = Stopwatch.GetTimestamp();
        if (_lastRemountTimestamp != 0 && (stamp - _lastRemountTimestamp) / (double)Stopwatch.Frequency < 2.0)
            return;
        _lastRemountTimestamp = stamp;

        await Task.Delay(800);
        var ok = await MountAsync(waitForShellReady: true);
        ClampPositionToWorkArea();
        RefreshReflections();
        AppLog.Info($"Explorer 重启后重挂载：{(ok ? "成功" : "失败")}");
    }

    private async Task RelayoutAfterDisplayChangeAsync()
    {
        await Task.Delay(300);
        RefreshWindowScale();
        ApplyLayout();
        ClampPositionToWorkArea();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmSettingChange:
                if ((long)wParam == SettingChangeDesktop)
                    _ = RemountAfterShellRestartAsync();
                break;

            case WmDisplayChange:
            case WmDpiChanged:
                _ = RelayoutAfterDisplayChangeAsync();
                break;

            case WmNcHitTest:
                // 只有托盘 + 放大生长带接收鼠标；上方纯透明区返回 HTTRANSPARENT 穿透，
                // 否则这条 158DIP 高的透明带会把桌面点击全部吃掉。
                if (!IsPointInHitRegion(hwnd, lParam))
                {
                    handled = true;
                    return new IntPtr(-1);   // HTTRANSPARENT
                }
                break;
        }

        return IntPtr.Zero;
    }

    private bool IsPointInHitRegion(IntPtr hwnd, IntPtr lParam)
    {
        var screenX = (short)((long)lParam & 0xFFFF);
        var screenY = (short)(((long)lParam >> 16) & 0xFFFF);

        var client = DockInterop.ScreenToClientPoint(hwnd, new PointInt32(screenX, screenY));
        var scale = WindowScale;

        // 生长带高度按当前 Smax 与图标尺寸算（配置恢复变大后命中区同步变大），并夹在 0..预留高度
        var smax = Math.Min(_settings.MaxScale, ReserveScaleCap);
        var growth = Math.Max(0, (smax - 1) * _settings.IconBaseSize) + 6;
        var left = (_trayLeftDip - 10) * scale;
        var right = (_trayLeftDip + _trayWidthDip + 10) * scale;
        var top = (_trayTopDip - growth - 6) * scale;
        var bottom = (_trayTopDip + _trayHeightDip + 4) * scale;

        return client.X >= left && client.X <= right && client.Y >= top && client.Y <= bottom;
    }

    // ———————————————————— 布局（Canvas 绝对定位） ————————————————————

    private void ApplyLayout(bool keepAnchors = true)
    {
        // 用上一次布局的 DIP 宽度校准“窗口坐标空间 / DIP”，保证尺寸变化时的居中锚定不被 DPI 放大
        if (_layoutWidth > 0 && _hasExplicitPosition)
            RefreshWindowScaleFrom(_layoutWidth);

        var baseSize = _settings.IconBaseSize;
        var count = _icons.Count;
        var spacing = _settings.Spacing;
        var trayHeight = _settings.TrayHeight;
        var corner = Math.Min(_settings.TrayCorner, trayHeight / 2.0);

        var contentWidth = count > 0 ? count * baseSize + (count - 1) * spacing : baseSize;
        var trayWidth = contentWidth + DockSettings.TrayHorizontalPadding * 2;

        // 横向预留：放大后两端图标也不出界。按当前 Smax 与图标数量算满幅余量
        // （全部图标都拉到 Smax 时会向两侧各长出 count*baseSize*(Smax-1)/2），
        // 否则中间放大时两端图标会被窗口边缘裁掉。
        var smaxCap = DockSettings.MaxMaxScale;
        var horizontalReserve = count * baseSize * (smaxCap - 1) / 2.0;
        var width = trayWidth + SideMargin * 2 + horizontalReserve * 2;
        var reserve = baseSize * (ReserveScaleCap - 1);      // 顶部透明预留
        var height = reserve + TopPadding + trayHeight + BottomPadding;

        // 用自己记录的上一次布局尺寸，而不是 ActualWidth（后者在连续重排时会滞后，导致位置来回漂移）
        var previousWidth = _layoutWidth;
        var previousHeight = _layoutHeight;
        _layoutWidth = width;
        _layoutHeight = height;

        Width = width;
        Height = height;
        DockCanvas.Width = width;
        DockCanvas.Height = height;

        // 托盘贴底居中（左右留出放大余量）
        var trayLeft = SideMargin + horizontalReserve;
        var trayTop = height - BottomPadding - trayHeight;

        _trayLeftDip = trayLeft;
        _trayTopDip = trayTop;
        _trayWidthDip = trayWidth;
        _trayHeightDip = trayHeight;
        _trayCornerDip = corner;

        Canvas.SetLeft(Tray, trayLeft);
        Canvas.SetTop(Tray, trayTop);
        Tray.Width = trayWidth;
        Tray.Height = trayHeight;
        Tray.CornerRadius = new CornerRadius(corner);

        // 阶段 7：玻璃子层跟着托盘尺寸/圆角走，流动高光按圆角裁剪
        GlassFlowLayer.Width = trayWidth;
        GlassFlowLayer.Height = trayHeight;
        GlassFlowLayer.Clip = new RectangleGeometry(new Rect(0, 0, trayWidth, trayHeight), corner, corner);
        FlowBand.Height = trayHeight;
        if (_flowTransform is not null)
            _flowTransform.X = _flowX = -240;

        // 反光层：与托盘同位置同尺寸，按圆角裁剪
        Canvas.SetLeft(ReflectionLayer, trayLeft);
        Canvas.SetTop(ReflectionLayer, trayTop);
        ReflectionLayer.Width = trayWidth;
        ReflectionLayer.Height = trayHeight;
        ReflectionLayer.Clip = new RectangleGeometry(new Rect(0, 0, trayWidth, trayHeight), corner, corner);

        // 图标：底边落在托盘垂直中心，放大时向上生长（原点 0.5,1）
        var iconTop = trayTop + (trayHeight - baseSize) / 2.0;
        _baseIconStartX = trayLeft + DockSettings.TrayHorizontalPadding;
        _baseCenters.Clear();

        for (var i = 0; i < _icons.Count; i++)
        {
            var icon = _icons[i];
            icon.Width = baseSize;
            icon.Height = baseSize;
            Canvas.SetTop(icon, iconTop);

            _baseCenters.Add(_baseIconStartX + i * (baseSize + spacing) + baseSize / 2.0);
        }

        RefreshReflections();
        ApplyMagnification();          // 按当前指针状态重排（无指针时回到原位）
        LogTrayGeometry();
        UpdateDebugOverlay();          // 诊断模式才画（GLASSDESK_DEBUG_LAYERS=1）

        if (!_hasExplicitPosition || !keepAnchors)
            return;

        // 尺寸变化时保持中心与底边，避免改参数时整条漂移
        var scale = WindowScale;
        if (Math.Abs(width - previousWidth) > 0.5)
        {
            var dx = (int)Math.Round((previousWidth - width) * scale / 2.0);
            _screenX += dx;
        }

        if (Math.Abs(height - previousHeight) > 0.5)
        {
            var dy = (int)Math.Round((previousHeight - height) * scale);
            _screenY += dy;
        }

        SetDockScreenPosition(_screenX, _screenY);
        ClampPositionToWorkArea();
    }

    // ———————————————————— 托盘材质：模拟玻璃 ————————————————————

    /// <summary>玻璃色调：预设色卡，FollowTheme 按系统深浅色取深灰/浅灰。</summary>
    public static Color ResolveGlassTintColor(DockGlassTint tint)
    {
        return tint switch
        {
            DockGlassTint.Ink => Color.FromRgb(0x1A, 0x1A, 0x1A),
            DockGlassTint.Graphite => Color.FromRgb(0x22, 0x26, 0x2E),
            DockGlassTint.LightGray => Color.FromRgb(0xF0, 0xF0, 0xF0),
            DockGlassTint.ColdWhite => Color.FromRgb(0xFA, 0xFB, 0xFF),
            DockGlassTint.NightBlue => Color.FromRgb(0x16, 0x23, 0x3A),
            _ => !ThemeService.IsLightTheme
                ? Color.FromRgb(0xF4, 0xF5, 0xF9)
                : Color.FromRgb(0x1A, 0x1A, 0x1A)
        };
    }

    private (Color tint, byte alpha) ResolveTrayTone()
    {
        // 托盘色调优先看阶段 7 的 GlassTint；TrayTone 只作为旧配置的回退来源
        var tint = _settings.GlassTint switch
        {
            DockGlassTint.FollowTheme when _settings.TrayTone == DockTrayTone.Dark => Color.FromRgb(0x17, 0x18, 0x1E),
            DockGlassTint.FollowTheme when _settings.TrayTone == DockTrayTone.Light => Color.FromRgb(0xF4, 0xF5, 0xF9),
            _ => ResolveGlassTintColor(_settings.GlassTint)
        };

        var alpha = AlphaFromOpacity(_settings.TrayTintOpacity);
        return (tint, alpha);
    }

    private bool _materialApplying;

    private void EnsureTrayMaterial()
    {
        if (_materialApplying) return;
        _materialApplying = true;

        try
        {
            var (tint, alpha) = ResolveTrayTone();
            ApplySimulatedGlass(tint, alpha);
        }
        finally
        {
            _materialApplying = false;
        }
    }

    /// <summary>半透明色调画刷；alpha 至少留 1，否则分层窗口会把托盘区点击穿透给桌面。</summary>
    private static Brush TintBrush(Color tint, byte alpha)
    {
        var a = (byte)Math.Clamp((int)alpha, 1, 0xE5);
        return new SolidColorBrush(Color.FromArgb(a, tint.R, tint.G, tint.B));
    }

    /// <summary>不透明度 0–0.9 → 8bit alpha（0–229）。</summary>
    private static byte AlphaFromOpacity(double opacity)
        => (byte)Math.Clamp(Math.Round(Math.Clamp(opacity, 0.0, 0.9) * 255), 0, 229);

    /// <summary>模拟玻璃：半透明色调层打底，噪点/高光/内阴影照常叠。</summary>
    private void ApplySimulatedGlass(Color tint, byte alpha)
    {
        Tray.Background = TintBrush(tint, alpha);
        Tray.BorderThickness = new Thickness(0);

        UpdateGlassVisuals(tint);
        SetMountSummary($"{_mountPart} · 托盘=模拟玻璃（无真实模糊）");
        AppLog.Info($"托盘材质 = 模拟玻璃（色调 #{tint.R:X2}{tint.G:X2}{tint.B:X2} α={alpha}）");
    }

    /// <summary>
    /// 阶段 7 视觉层：噪点（中层）+ 内阴影（上下/左右暗角）+ 边缘高光（1px）+ 外阴影 + 流动高光。
    /// 所有层都跟着 Tray.CornerRadius，图标与反光仍在它们之上。
    /// </summary>
    private void UpdateGlassVisuals(Color tint)
    {
        _noiseTile ??= CreateNoiseTile();

        // 中层：噪点平铺（纯噪声纹理，强度由 Opacity 给）
        GlassNoiseLayer.Background = new ImageBrush(_noiseTile)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 64, 64),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        };
        GlassNoiseLayer.Opacity = _settings.GlassNoise;

        // 内阴影：竖直 + 水平各一层，避免只压暗上下两条
        var shadow = _settings.InnerShadow;
        GlassInnerShadowV.BorderBrush = BuildInnerShadowBrush(shadow, horizontal: false);
        GlassInnerShadowH.BorderBrush = BuildInnerShadowBrush(shadow * 0.7, horizontal: true);

        // 边缘高光：顶部最亮，到底部几乎消失
        GlassHighlightLayer.BorderBrush = BuildEdgeHighlightBrush(tint, _settings.EdgeHighlight, _debugLayers);

        // 外阴影：只作用托盘这一块，落在 Dock 窗口的透明区
        UpdateOuterShadow();
        UpdateFlowHighlight();
    }

    private static Brush BuildInnerShadowBrush(double strength, bool horizontal)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = horizontal ? new Point(0, 0) : new Point(0, 0),
            EndPoint = horizontal ? new Point(1, 0) : new Point(0, 1)
        };

        var dark = Color.FromArgb((byte)Math.Clamp(Math.Round(strength * 255), 0, 255), 0, 0, 0);
        brush.GradientStops.Add(new GradientStop(dark, 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.32));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.68));
        brush.GradientStops.Add(new GradientStop(dark, 1));

        brush.Freeze();
        return brush;
    }

    /// <summary>1px 边缘高光：强度取 EdgeHighlight（0–0.3），上亮下暗。</summary>
    private static Brush BuildEdgeHighlightBrush(Color tint, double strength, bool debug = false)
    {
        if (debug) return Brushes.Red;

        var light = tint.R > 0x80;
        var top = (byte)Math.Clamp(Math.Round(strength * 255), 0, 255);
        var mid = (byte)Math.Clamp(Math.Round(top * 0.55), 0, 255);
        var bottom = (byte)Math.Clamp(Math.Round(top * 0.3), 0, 255);

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };

        brush.GradientStops.Add(new GradientStop(Color.FromArgb(top, 255, 255, 255), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(mid, 255, 255, 255), 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(bottom, 255, 255, 255), 1));

        if (light)
        {
            // 浅色玻璃：下沿补一点暗边，否则边缘会“飘”起来
            brush.GradientStops[2] = new GradientStop(Color.FromArgb(bottom, 0, 0, 0), 1);
        }

        brush.Freeze();
        return brush;
    }

    private void UpdateOuterShadow()
    {
        if (!_settings.IsOuterShadowEnabled || _settings.OuterShadowOpacity <= 0)
        {
            Tray.Effect = null;
            return;
        }

        Tray.Effect = new DropShadowEffect
        {
            BlurRadius = _settings.OuterShadowBlur,
            ShadowDepth = 3,
            Direction = 270,
            Opacity = _settings.OuterShadowOpacity,
            Color = Colors.Black,
            RenderingBias = RenderingBias.Performance
        };
    }

    private DispatcherTimer? _flowTimer;
    private TranslateTransform? _flowTransform;
    private double _flowX;

    /// <summary>流动高光：18fps 定时器平移一条水平高光带，关闭时停表并隐藏。</summary>
    private void UpdateFlowHighlight()
    {
        var enabled = _settings.IsFlowHighlightEnabled;

        if (!enabled)
        {
            _flowTimer?.Stop();
            GlassFlowLayer.Opacity = 0;
            return;
        }

        GlassFlowLayer.Opacity = 1;

        if (FlowBand.Background is null)
        {
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(22, 255, 255, 255), 0.45));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(38, 255, 255, 255), 0.5));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(22, 255, 255, 255), 0.55));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            gradient.Freeze();
            FlowBand.Background = gradient;
        }

        _flowTransform ??= new TranslateTransform();
        FlowBand.RenderTransform = _flowTransform;
        GlassFlowLayer.Width = _trayWidthDip;
        GlassFlowLayer.Height = _trayHeightDip;
        GlassFlowLayer.Clip = new RectangleGeometry(new Rect(0, 0, _trayWidthDip, _trayHeightDip), _trayCornerDip, _trayCornerDip);

        if (_flowTimer is null)
        {
            _flowTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(55)   // ≈18fps，避免 60fps 空转
            };
            _flowTimer.Tick += (_, _) =>
            {
                if (!_settings.IsFlowHighlightEnabled) return;

                var step = _trayWidthDip * (0.06 / _settings.FlowPeriodSeconds) * 6.0;
                _flowX += step;
                if (_flowX > _trayWidthDip + 240) _flowX = -240;
                _flowTransform!.X = _flowX;
            };
        }

        if (!_flowTimer.IsEnabled)
        {
            _flowX = -240;
            _flowTransform.X = _flowX;
            _flowTimer.Start();
        }
    }

    /// <summary>64×64 随机噪点（alpha 很低的白色），只在启动时生成一次。</summary>
    private static ImageSource CreateNoiseTile()
    {
        const int size = 64;
        const int stride = size * 4;

        var pixels = new byte[stride * size];
        var random = new Random(20261125);

        for (var i = 0; i < pixels.Length; i += 4)
        {
            var v = random.Next(0, 26);
            pixels[i] = 255;
            pixels[i + 1] = 255;
            pixels[i + 2] = 255;
            pixels[i + 3] = (byte)(v > 12 && random.Next(0, 3) == 0 ? v : v / 3);
        }

        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// 诊断模式：把反光层整块染蓝并描 1px 蓝边，用来判断白条是不是反光/遮罩层画出来的。
    /// 只在 GLASSDESK_DEBUG_LAYERS=1 时生效，正常启动不创建任何额外元素。
    /// </summary>
    private void UpdateDebugOverlay()
    {
        if (!_debugLayers) return;

        if (_debugReflectionBox is null)
        {
            _debugReflectionBox = new Border
            {
                BorderThickness = new Thickness(1),
                BorderBrush = Brushes.Blue,
                Background = new SolidColorBrush(Color.FromArgb(46, 0, 90, 255)),
                IsHitTestVisible = false
            };

            DockCanvas.Children.Insert(0, _debugReflectionBox);   // 压在最底层，透过托盘可见
        }

        Canvas.SetLeft(_debugReflectionBox, _trayLeftDip);
        Canvas.SetTop(_debugReflectionBox, _trayTopDip);
        _debugReflectionBox.Width = _trayWidthDip;
        _debugReflectionBox.Height = _trayHeightDip;
        _debugReflectionBox.CornerRadius = new CornerRadius(_trayCornerDip);
    }

    /// <summary>把托盘面板的屏幕物理矩形记进日志（只在变化时写一条），供验收截图定位与回归对比。</summary>
    private string _lastTrayGeometry = "";

    private void LogTrayGeometry()
    {
        var scale = WindowScale;
        var x = _screenX + (int)Math.Round(_trayLeftDip * scale);
        var y = _screenY + (int)Math.Round(_trayTopDip * scale);
        var w = (int)Math.Round(_trayWidthDip * scale);
        var h = (int)Math.Round(_trayHeightDip * scale);
        var note = $"托盘面板 rect=({x},{y}) {w}x{h} · 圆角={_trayCornerDip:F0}DIP/{_trayCornerDip * scale:F0}px · scale={scale:F2}";
        if (note == _lastTrayGeometry) return;
        _lastTrayGeometry = note;
        AppLog.Info(note);
    }





    // ———————————————————— 阶段 4：反光（一次性预计算） ————————————————————

    private sealed class ReflectionVisual
    {
        public FrameworkElement Element { get; init; } = null!;
        public DockReflectionStyle Style { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
    }

    private DockReflectionStyle _reflectionStyle = DockReflectionStyle.None;
    private double _reflectionBaseSize = -1;
    private double _reflectionIntensityBuilt = -1;

    /// <summary>反光是否生效：总开关关闭或样式=None 都视为关闭。</summary>
    private DockReflectionStyle EffectiveReflectionStyle
        => _settings.IsReflectionEnabled ? _settings.ReflectionStyle : DockReflectionStyle.None;

    private void RefreshReflections(bool force = false)
    {
        var style = EffectiveReflectionStyle;
        var baseSize = _settings.IconBaseSize;
        var intensity = _settings.ReflectionIntensity;

        if (force || _reflections.Count != _icons.Count ||
            _reflectionStyle != style || Math.Abs(_reflectionBaseSize - baseSize) > 0.1 ||
            Math.Abs(_reflectionIntensityBuilt - intensity) > 0.001)
        {
            BuildReflections();
        }
    }

    private void BuildReflections()
    {
        foreach (var visual in _reflections)
        {
            if (visual.Element is Image image)
                image.Source = null;              // 旧位图立刻松手，不留 GDI 句柄
            ReflectionLayer.Children.Remove(visual.Element);
        }

        _reflections.Clear();
        ReflectionLayer.Children.Clear();          // 兜底：任何历史残留一律清掉，保证 1:1 对应

        _reflectionStyle = EffectiveReflectionStyle;
        _reflectionBaseSize = _settings.IconBaseSize;
        _reflectionIntensityBuilt = _settings.ReflectionIntensity;

        if (_reflectionStyle == DockReflectionStyle.None)
            return;

        for (var i = 0; i < _icons.Count; i++)
        {
            AddReflectionVisual(i);

            // 建好立刻对齐（否则首次布局前会堆在图层原点，看起来像“浮在托盘左上角的光斑”）
            var left = Canvas.GetLeft(_icons[i]);
            UpdateReflectionGeometry(i, double.IsNaN(left) ? 0 : left, _icons[i].ScaleTransform.ScaleX);
        }
    }

    private void AddReflectionVisual(int index, ImageSource? sourceOverride = null)
    {
        if (_reflectionStyle == DockReflectionStyle.None)
            return;

        var icon = _icons[index];
        var source = sourceOverride ?? icon.IconSource;   // DP 回调里 IconImage.Source 可能还没刷新
        var baseSize = (double)_settings.IconBaseSize;
        var intensity = _settings.ReflectionIntensity;

        if (_reflectionStyle == DockReflectionStyle.IconReflection)
        {
            var height = baseSize * 0.36;
            var widthPx = (int)Math.Round(baseSize * WindowScale);
            var heightPx = (int)Math.Max(1, Math.Round(height * WindowScale));

            // 反光强度直接映射倒影顶部 alpha（0.2–1.0），位图在加载时算一次，之后只做几何变换
            ImageSource? bitmap = ReflectionFactory.CreateReflection(source, widthPx, heightPx, intensity);

            var image = new Image
            {
                Source = bitmap,
                Width = baseSize,
                Height = height,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0),
                RenderTransform = new ScaleTransform(1, 1)
            };

            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            ReflectionLayer.Children.Add(image);


            _reflections.Add(new ReflectionVisual
            {
                Element = image,
                Style = DockReflectionStyle.IconReflection,
                Width = baseSize,
                Height = height
            });

            return;
        }

        // B：主色光斑 —— 采样一次主色，之后只做几何变换
        var color = ReflectionFactory.SampleDominantColor(source);
        var radius = baseSize * 0.95;
        var glowHeight = Math.Max(baseSize * 0.3, _trayHeightDip * 0.5);

        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        // 光斑中心 alpha 随强度缩放：0.6 基准 → 72，范围 clamp 24–110
        var centerAlpha = (byte)Math.Clamp(Math.Round(72 * (intensity / 0.6)), 24, 110);
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(centerAlpha, color.R, color.G, color.B), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(centerAlpha * 0.42), color.R, color.G, color.B), 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1));

        var ellipse = new Ellipse
        {
            Width = radius,
            Height = glowHeight,
            Fill = brush,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0),
            RenderTransform = new ScaleTransform(1, 1)
        };

        ReflectionLayer.Children.Add(ellipse);

        _reflections.Add(new ReflectionVisual
        {
            Element = ellipse,
            Style = DockReflectionStyle.GlowSpot,
            Width = radius,
            Height = glowHeight
        });
    }

    /// <summary>反光跟随图标：只改 Left 与 ScaleTransform，不重采样颜色。</summary>
    private void UpdateReflectionGeometry(int index, double iconLeft, double scale)
    {
        if (index >= _reflections.Count) return;

        var visual = _reflections[index];
        var baseSize = (double)_settings.IconBaseSize;

        if (visual.Style == DockReflectionStyle.IconReflection)
        {
            // 从图标底边往下 2px 起，宽度与图标同步缩放
            Canvas.SetLeft(visual.Element, iconLeft - _trayLeftDip);
            Canvas.SetTop(visual.Element, (_trayHeightDip + baseSize) / 2.0 - 2);
        }
        else
        {
            Canvas.SetLeft(visual.Element, iconLeft + baseSize / 2.0 - visual.Width / 2.0 - _trayLeftDip);
            Canvas.SetTop(visual.Element, _trayHeightDip - visual.Height * 0.85);
        }

        var transform = (ScaleTransform)visual.Element.RenderTransform;
        transform.ScaleX = scale;
        transform.ScaleY = 1;
    }

    // ———————————————————— 阶段 4：距离放大 + 推开布局 ————————————————————

    private void RootGrid_MouseMove(object sender, MouseEventArgs e)
    {
        Tray_MouseMove(sender, e);          // 先走拖动（按住时把整条 Dock 跟着光标走）

        var position = e.GetPosition(DockCanvas);
        _lastMoveTimestamp = Stopwatch.GetTimestamp();
        NotePointerInside();                // 阶段 8：刷新离开计时并解除自动降档
        _settleLogged = false;

        if (_pointerInside && Math.Abs(position.X - _pointerX) < 0.5)
            return;

        _pointerX = position.X;
        _pointerInside = true;
        _zoomAmplitude = 1.0;

        if (!_fastScaling)
            SetFastScaling(true);

        EnsureMagnificationLoop();
    }

    private void RootGrid_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_pointerInside) return;

        _lastPointerInsideTimestamp = Stopwatch.GetTimestamp();   // 阶段 8：自动降档从这里开始计时
        _pointerInside = false;      // 交给 Rendering 缓动回落（180ms）
        EnsureMagnificationLoop();
    }

    private void EnsureMagnificationLoop()
    {
        if (_renderingHooked || !IsLoaded || !IsVisible) return;

        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        _springAccumulator = 0;
        _lastRenderingTime = TimeSpan.MinValue;
        _frameTimes.Clear();
        _peakScaleOvershoot = 0;
        _peakLeftOvershoot = 0;
        CompositionTarget.Rendering += OnRendering;
        _renderingHooked = true;
    }

    /// <summary>验收用：记录本轮弹簧的 overshoot 峰值。</summary>
    private void LogSpringSettle()
    {
        if (!_fpsLogEnabled) return;

        AppLog.Info($"spring settle: overshootScale={_peakScaleOvershoot:F3} overshootLeft={_peakLeftOvershoot:F2}px damping={_settings.BounceDamping:F0}");
        _peakScaleOvershoot = 0;
        _peakLeftOvershoot = 0;
    }

    private void StopMagnification()
    {
        if (!_renderingHooked) return;

        CompositionTarget.Rendering -= OnRendering;
        _renderingHooked = false;
        _lastRenderingTime = TimeSpan.MinValue;
    }

    // ———————————————————— 阶段 8：高性能模式 ————————————————————

    /// <summary>最近一秒滑动窗口实测帧率（面板与日志读取，不落盘）。</summary>
    public double CurrentFps { get; private set; }

    /// <summary>当前渲染档位的一句话描述（面板状态栏用）。</summary>
    public string PerformanceSummary => _global.PerformanceMode switch
    {
        DockPerformanceMode.HighRefresh when _perfDowgraded => "HighRefresh（已自动降档）",
        DockPerformanceMode.HighRefresh => "HighRefresh（常驻渲染）",
        _ => "Normal（省电）"
    };

    /// <summary>读取显示器刷新率并回填设置模型（面板据此显示“当前显示器 X Hz / 硬件上限”）。</summary>
    private void ApplyDisplayRefreshRate()
    {
        var hwnd = _source?.Handle ?? IntPtr.Zero;
        var hz = DisplayInfo.GetRefreshRate(hwnd);

        if (hz > 0)
            _global.DisplayRefreshRate = hz;

        AppLog.Info($"[性能] 显示器刷新率={hz}Hz · 模式={_global.PerformanceMode} · 自动降档={_global.AutoDowngradeSeconds:0}s · 始终高性能={_global.IsHighRefreshAlways} · 目标={DockSettings.HighRefreshTargetFps}fps");
    }

    /// <summary>
    /// 按设置同步渲染档位。Normal 完整保留阶段 6 的省电行为；
    /// HighRefresh 解除节流：Rendering 常驻、全程 HighQuality、弹簧跟随实际 dt。
    /// 注意：这里不改变显示器刷新率，60Hz 硬件上仍然是 60fps 上限。
    /// </summary>
    private void SyncPerformanceMode()
    {
        if (!_startupCompleted) return;

        if (_global.PerformanceMode != DockPerformanceMode.HighRefresh)
        {
            if (_highRefreshActive || _perfDowgraded)
                AppLog.Info("[性能] 切回 Normal：静止 200ms 后恢复高质量，弹簧收敛即停 Rendering");

            _highRefreshActive = false;
            _perfDowgraded = false;
            _frameTimes.Clear();
            CurrentFps = 0;
            return;
        }

        if (_perfDowgraded || !_windowActive || !IsVisible) return;

        var firstTime = !_highRefreshActive;
        _highRefreshActive = true;
        _lastPointerInsideTimestamp = Stopwatch.GetTimestamp();   // 从进入高性能这一刻起算自动降档
        _springAccumulator = 0;
        _lastRenderingTime = TimeSpan.MinValue;
        if (_fastScaling) SetFastScaling(false);      // 高性能模式全程高质量，不做降采样切换
        EnsureMagnificationLoop();

        if (firstTime)
            AppLog.Info($"[性能] HighRefresh 开启：Rendering 常驻（失焦 / 不可见 / 拖动时暂停）· 显示器 {_global.DisplayRefreshRate}Hz · 目标 {DockSettings.HighRefreshTargetFps}fps");
    }

    /// <summary>鼠标在 Dock 内：刷新离开计时，并解除自动降档。</summary>
    private void NotePointerInside()
    {
        _lastPointerInsideTimestamp = Stopwatch.GetTimestamp();

        if (!_perfDowgraded) return;

        _perfDowgraded = false;
        AppLog.Info("[性能] 鼠标重新进入 Dock，恢复 HighRefresh");
        SyncPerformanceMode();
    }

    /// <summary>自动降档：鼠标离开超过 AutoDowngradeSeconds（且未勾选“始终高性能”）时临时回到省电行为。</summary>
    private void TryAutoDowngrade(long now)
    {
        if (_global.IsHighRefreshAlways || _global.AutoDowngradeSeconds <= 0) return;
        if (_pointerInside) return;

        var idle = (now - _lastPointerInsideTimestamp) / (double)Stopwatch.Frequency;
        if (idle < _global.AutoDowngradeSeconds) return;

        _perfDowgraded = true;
        _highRefreshActive = false;
        _springAccumulator = 0;
        _frameTimes.Clear();
        CurrentFps = 0;

        AppLog.Info($"[性能] 鼠标离开 {idle:F1}s 超过阈值 {_global.AutoDowngradeSeconds:0}s → 自动降档到 Normal 省电行为");
    }

    /// <summary>滑动窗口 FPS：用 CompositionTarget.Rendering 的合成时间戳算最近 1 秒平均帧率。</summary>
    private void SampleFps(TimeSpan renderingTime)
    {
        if (renderingTime == TimeSpan.MinValue) return;

        _frameTimes.Add(renderingTime);
        while (_frameTimes.Count > 0 && (renderingTime - _frameTimes[0]).TotalSeconds > 1.0)
            _frameTimes.RemoveAt(0);

        if (_frameTimes.Count < 2) return;

        var span = (renderingTime - _frameTimes[0]).TotalSeconds;
        if (span > 0.2)
            CurrentFps = (_frameTimes.Count - 1) / span;
    }

    /// <summary>
    /// 每帧只做几何计算。
    /// Normal：鼠标静止 200ms 后恢复高质量并停掉 Rendering（阶段 6 的省电行为）。
    /// HighRefresh（阶段 8）：Rendering 常驻，弹簧跟随实际帧间隔 dt（RenderingTime 差值，钳制 1/240–1/30），
    /// 全程 HighQuality；仅在失焦 / 不可见 / 拖动中暂停，鼠标离开超过 AutoDowngradeSeconds 自动降档。
    /// </summary>
    private void OnRendering(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var frameTime = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.MinValue;

        double dt;
        if (_highRefreshActive && frameTime != TimeSpan.MinValue)
        {
            dt = _lastRenderingTime == TimeSpan.MinValue
                ? FixedStep
                : (frameTime - _lastRenderingTime).TotalSeconds;

            _lastRenderingTime = frameTime;
            dt = Math.Clamp(dt, MinFrameDelta, MaxFrameDelta);
        }
        else
        {
            dt = Math.Min(0.05, (now - _lastFrameTimestamp) / (double)Stopwatch.Frequency);
            _lastRenderingTime = TimeSpan.MinValue;
        }

        _lastFrameTimestamp = now;

        if (_isDragging || !IsVisible)
        {
            _lastRenderingTime = TimeSpan.MinValue;      // 拖动 / 不可见期间暂停物理，回来重新起算
            return;
        }

        SampleFps(frameTime);

        // 诊断计数：GLASSDESK_FPS=1 或高性能模式下每秒写一行 fps（记录硬件上限与实测值）
        if (_fpsLogEnabled || _highRefreshActive)
        {
            _fpsFrames++;
            if ((now - _fpsWindowStart) / (double)Stopwatch.Frequency >= 1.0)
            {
                var windowFps = _fpsFrames / ((now - _fpsWindowStart) / (double)Stopwatch.Frequency);
                if (windowFps > 0) CurrentFps = windowFps;

                if (_fpsLogEnabled)
                    AppLog.Info($"fps={CurrentFps:F1} (mode={(_highRefreshActive ? "HighRefresh" : "Normal")}, hw={_global.DisplayRefreshRate}Hz, pointerInside={_pointerInside}, amplitude={_zoomAmplitude:F2})");

                _fpsFrames = 0;
                _fpsWindowStart = now;
            }
        }

        var count = _icons.Count;
        if (count == 0)
        {
            StopMagnification();
            return;
        }

        EnsureSpringBuffers(count);

        if (_highRefreshActive && !_pointerInside)
            TryAutoDowngrade(now);

        if (_highRefreshActive && !_pointerInside && _zoomAmplitude <= 0 && !_fastScaling && SpringsSettled())
        {
            // 已收敛：回调继续常驻（用来测帧率 / 计时自动降档），但不再重复写布局
            return;
        }

        if (_highRefreshActive)
            _springAccumulator = 0;          // 高性能模式不累积固定步长

        if (!_pointerInside)
        {
            _zoomAmplitude -= dt / ReturnDuration;     // 目标幅值先回落，弹簧再柔顺跟随
            if (_zoomAmplitude <= 0) _zoomAmplitude = 0;
        }

        ComputeTargets(_zoomAmplitude);

        if (_highRefreshActive)
        {
            IntegrateFixed(dt);              // 高性能：跟随实际 dt，不再用 1/60 累加器
            ClampLeftOrder();
        }
        else
        {
            StepSprings(dt);                 // Normal：阶段 6 的固定步长积分
        }

        WriteFrame();

        var keepRendering = _highRefreshActive;

        // 完全回落 + 弹簧静止：对齐终态。Normal 下停掉回调（空闲不空转），HighRefresh 下继续常驻
        if (!_pointerInside && _zoomAmplitude <= 0 && SpringsSettled())
        {
            SnapToTargets();
            WriteFrame();
            if (_fastScaling) SetFastScaling(false);
            if (!_settleLogged) { LogSpringSettle(); _settleLogged = true; }

            if (!keepRendering)
            {
                StopMagnification();
                return;
            }
        }
        else if (_fastScaling && (now - _lastMoveTimestamp) / (double)Stopwatch.Frequency > FastScalingWindow)
        {
            SetFastScaling(false);

            // 鼠标静止且放大到位：Normal 下布局是终态，停掉 Rendering
            if (!keepRendering && _pointerInside && _zoomAmplitude >= 0.999 && SpringsSettled())
            {
                LogSpringSettle();
                StopMagnification();
            }
        }
    }

    private void EnsureSpringBuffers(int count)
    {
        if (_scalePos.Length == count && _targetLeft.Length == count) return;

        _scalePos = new double[count];
        _scaleVel = new double[count];
        _leftPos = new double[count];
        _leftVel = new double[count];
        _targetScale = new double[count];
        _targetLeft = new double[count];
        _prevTargetScale = new double[count];
        _prevTargetLeft = new double[count];

        ComputeTargets(_zoomAmplitude);
        SnapToTargets();
        _prevTargetScale = (double[])_targetScale.Clone();
        _prevTargetLeft = (double[])_targetLeft.Clone();
    }

    /// <summary>目标值：仍由距离余弦公式给出；Left 由累加宽度 + 中心锚定算出。</summary>
    private void ComputeTargets(double amplitude)
    {
        var count = _icons.Count;
        var baseSize = (double)_settings.IconBaseSize;
        var spacing = (double)_settings.Spacing;
        var smax = _settings.MaxScale;
        var radius = Math.Max(1.0, _settings.InfluenceRadius);
        var active = _settings.IsMagnifyEnabled && amplitude > 0.001 && !double.IsNegativeInfinity(_pointerX);

        var total = 0.0;

        for (var i = 0; i < count; i++)
        {
            var scale = 1.0;

            if (active)
            {
                var distance = Math.Abs(_pointerX - _baseCenters[i]);
                var t = Math.Clamp(distance / radius, 0.0, 1.0);
                var factor = 1 + (smax - 1) * 0.5 * (1 + Math.Cos(Math.PI * t));   // 余弦衰减
                scale = 1 + (factor - 1) * amplitude;
            }

            _targetScale[i] = scale;
            total += baseSize * scale + spacing;
        }

        total -= spacing;

        var baseTotal = count * baseSize + (count - 1) * spacing;
        var shift = (baseTotal - total) / 2.0;        // 锚定中心：整体偏移 -Δ/2，避免整条 Dock 滑动
        var x = _baseIconStartX + shift;

        for (var i = 0; i < count; i++)
        {
            _targetLeft[i] = x;
            x += baseSize * _targetScale[i] + spacing;
        }
    }

    /// <summary>
    /// 固定步长（1/60s）积分：帧率抖动时按累加器补步，物理结果与帧率无关。
    /// scale 用设置里的阻尼（低/中/高 → 30/22/16），Left 固定 38（接近临界阻尼）。
    /// </summary>
    private void StepSprings(double dt)
    {
        _springAccumulator += dt;

        var steps = 0;
        while (_springAccumulator >= FixedStep && steps < 6)
        {
            IntegrateFixed(FixedStep);
            _springAccumulator -= FixedStep;
            steps++;
        }

        // 卡顿时直接丢掉积压，避免一次补太多步造成跳变
        if (steps >= 6) _springAccumulator = 0;

        ClampLeftOrder();
    }

    private void IntegrateFixed(double h)
    {
        var scaleDamping = _settings.BounceDamping;

        for (var i = 0; i < _icons.Count && i < _scalePos.Length; i++)
        {
            // 只统计“目标不再变化或被抬高”的图标：目标骤降时的偏差是跟随滞后，不是 overshoot
            var targetSteady = Math.Abs(_targetScale[i] - _prevTargetScale[i]) < 1e-6
                               && Math.Abs(_targetLeft[i] - _prevTargetLeft[i]) < 1e-6;

            StepAxis(ref _scalePos[i], ref _scaleVel[i], _targetScale[i], SpringStiffness, scaleDamping, h);
            StepAxis(ref _leftPos[i], ref _leftVel[i], _targetLeft[i], SpringStiffness, LeftDamping, h);

            if (targetSteady)
            {
                if (_peakScaleOvershoot < _scalePos[i] - _targetScale[i])
                    _peakScaleOvershoot = _scalePos[i] - _targetScale[i];

                if (Math.Abs(_leftPos[i] - _targetLeft[i]) > Math.Abs(_peakLeftOvershoot))
                    _peakLeftOvershoot = _leftPos[i] - _targetLeft[i];
            }

            _prevTargetScale[i] = _targetScale[i];
            _prevTargetLeft[i] = _targetLeft[i];
        }
    }

    /// <summary>阻尼弹簧：a = k(target − x) − c·v（mass = 1）。</summary>
    private static void StepAxis(ref double x, ref double v, double target, double stiffness, double damping, double h)
    {
        var acceleration = stiffness * (target - x) - damping * v;
        v += acceleration * h;
        x += v * h;
    }

    /// <summary>
    /// Left 单调约束：从左到右必须递增，且相邻间距不小于 Spacing。
    /// 违反时把该图标夹到下限并清零速度，防止弹簧过冲造成图标互相穿透。
    /// </summary>
    private void ClampLeftOrder()
    {
        var count = Math.Min(_icons.Count, _leftPos.Length);
        if (count < 2) return;

        var baseSize = (double)_settings.IconBaseSize;
        var minGap = Math.Max(0.0, (double)_settings.Spacing);

        for (var i = 1; i < count; i++)
        {
            var minLeft = _leftPos[i - 1] + baseSize * _scalePos[i - 1] + minGap;
            if (_leftPos[i] < minLeft)
            {
                _leftPos[i] = minLeft;
                if (_leftVel[i] < 0) _leftVel[i] = 0;
            }
        }
    }

    /// <summary>收敛判定：位置差与速度都小于 0.001 时算静止（否则会长期做微小抖动）。</summary>
    private bool SpringsSettled()
    {
        for (var i = 0; i < _icons.Count && i < _scalePos.Length; i++)
        {
            if (Math.Abs(_targetLeft[i] - _leftPos[i]) >= 0.001) return false;
            if (Math.Abs(_leftVel[i]) >= 0.001) return false;
            if (Math.Abs(_targetScale[i] - _scalePos[i]) >= 0.001) return false;
            if (Math.Abs(_scaleVel[i]) >= 0.001) return false;
        }

        return true;
    }

    private void SnapToTargets()
    {
        for (var i = 0; i < _icons.Count && i < _scalePos.Length; i++)
        {
            _scalePos[i] = _targetScale[i];
            _scaleVel[i] = 0;
            _leftPos[i] = _targetLeft[i];
            _leftVel[i] = 0;
        }
    }

    /// <summary>把当前弹簧状态写到界面（Canvas.Left + ScaleTransform + 反光几何）。</summary>
    private void WriteFrame()
    {
        for (var i = 0; i < _icons.Count && i < _scalePos.Length; i++)
        {
            var icon = _icons[i];
            Canvas.SetLeft(icon, _leftPos[i]);
            icon.ScaleTransform.ScaleX = _scalePos[i];
            icon.ScaleTransform.ScaleY = _scalePos[i];

            UpdateReflectionGeometry(i, _leftPos[i], _scalePos[i]);
        }
    }

    /// <summary>
    /// 非动画路径（布局变化 / 参数变化 / 启动）用：直接算出目标并落位，不引入弹簧惯性。
    /// </summary>
    private void ApplyMagnification()
    {
        var count = _icons.Count;
        if (count == 0) return;

        EnsureSpringBuffers(count);
        ComputeTargets(_zoomAmplitude);
        SnapToTargets();
        WriteFrame();
    }

    /// <summary>图标位图补取完成后由 App 调用：重建图标列表并重排一次（不动位置锚点）。</summary>
    public void RefreshIconsAfterHydration()
    {
        RebuildIcons();
        ApplyLayout();
        RefreshReflections(force: true);
    }

    private void SetFastScaling(bool fast)
    {
        _fastScaling = fast;

        foreach (var icon in _icons)
            icon.SetFastScaling(fast);
    }

    // ———————————————————— 数据绑定 ————————————————————

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Workspace.SelectedGroup):
                AttachGroup(_workspace.SelectedGroup);
                SyncActiveCollection();
                break;

            case nameof(Workspace.SelectedCollection):
            case nameof(Workspace.ActiveCollection):
            case nameof(Workspace.Dock):
                SyncActiveCollection();
                break;
        }
    }

    private void OnGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CollectionGroup.SelectedCollection))
            SyncActiveCollection();
    }

    private void AttachGroup(CollectionGroup? group)
    {
        if (_group is not null)
            _group.PropertyChanged -= OnGroupChanged;

        _group = group;

        if (_group is not null)
            _group.PropertyChanged += OnGroupChanged;
    }

    private void AttachCollection(Collection? collection)
    {
        if (_collection is not null)
            _collection.Items.CollectionChanged -= OnCollectionItemsChanged;

        _collection = collection;

        if (_collection is not null)
            _collection.Items.CollectionChanged += OnCollectionItemsChanged;
    }

    private void OnCollectionItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildIcons();
        ApplyLayout();
    }

    /// <summary>
    /// 切换活动分组：Settings、Items、材质、反光和位置一起切换。
    /// 弹簧/放大状态在任何换组路径上都先归零，避免旧组的动量带到新组。
    /// </summary>
    private void SyncActiveCollection()
    {
        AttachSettings(_workspace.Dock);
        AttachGroup(_workspace.SelectedGroup);
        AttachCollection(_workspace.ActiveCollection);

        ResetInteractionState();
        RebuildIcons();
        ApplyLayout();
        EnsureTrayMaterial();
        RefreshReflections(force: true);
        ApplyMagnification();

        if (_startupCompleted)
            RestorePositionOrDefault();
    }

    private void ResetInteractionState()
    {
        _pointerInside = false;
        _pointerX = double.NegativeInfinity;
        _zoomAmplitude = 0;
        _pressIcon = null;
        StopMagnification();
    }

    private void OnGlobalChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GlobalSettings.PerformanceMode):
            case nameof(GlobalSettings.AutoDowngradeSeconds):
            case nameof(GlobalSettings.IsHighRefreshAlways):
                SyncPerformanceMode();
                break;
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DockSettings.IconCount):
                RebuildIcons();
                ApplyLayout();
                break;

            case nameof(DockSettings.IconBaseSize):
            case nameof(DockSettings.Spacing):
            case nameof(DockSettings.TrayHeight):
            case nameof(DockSettings.TrayCorner):
                ApplyLayout();
                break;

            case nameof(DockSettings.MaxScale):
            case nameof(DockSettings.InfluenceRadius):
                EnsureMagnificationLoop();     // 参数改动立即重算一次
                ApplyMagnification();
                break;

            case nameof(DockSettings.ReflectionStyle):
            case nameof(DockSettings.IsReflectionEnabled):
                BuildReflections();
                ApplyMagnification();
                break;

            case nameof(DockSettings.ReflectionIntensity):
                RefreshReflections();         // 位图按新 alpha 重算一次（仅滑块变动时）
                ApplyMagnification();
                break;

            case nameof(DockSettings.TrayTone):
            case nameof(DockSettings.TrayTintOpacity):
            case nameof(DockSettings.GlassTint):
                EnsureTrayMaterial();
                break;

            // 只改叠加层参数，不重建托盘底色
            case nameof(DockSettings.GlassNoise):
            case nameof(DockSettings.EdgeHighlight):
            case nameof(DockSettings.InnerShadow):
            case nameof(DockSettings.IsOuterShadowEnabled):
            case nameof(DockSettings.OuterShadowBlur):
            case nameof(DockSettings.OuterShadowOpacity):
            case nameof(DockSettings.IsFlowHighlightEnabled):
            case nameof(DockSettings.FlowSpeed):
                UpdateGlassVisuals(ResolveTrayTone().tint);
                break;

            case nameof(DockSettings.IsMagnifyEnabled):
                if (!_settings.IsMagnifyEnabled)
                {
                    _pointerInside = false;
                    _zoomAmplitude = 0;
                    StopMagnification();
                }
                ApplyMagnification();
                break;

            case nameof(DockSettings.IsPositionLocked):
                // 锁定只关闭拖动入口，图标点击/悬停不受影响
                break;

            case nameof(DockSettings.IconCornerRadius):
                // 圆角实时生效：遮罩跟随 CornerRadius 绑定，只改属性不重建位图
                foreach (var icon in _icons)
                    icon.CornerRadius = _settings.IconCornerRadius;
                break;

            // 性能档位是全局设置，由 OnGlobalChanged 处理
            case nameof(DockSettings.BounceStrength):
                // 阻尼每帧从 _settings.BounceDamping 读取，这里只需确保回调在跑
                EnsureMagnificationLoop();
                break;
        }
    }

    private void RebuildIcons()
    {
        foreach (var icon in _icons)
        {
            icon.MouseLeftButtonDown -= Icon_MouseLeftButtonDown;
            icon.MouseLeftButtonDown -= Icon_MouseLeftButtonDown;
            icon.MouseLeftButtonUp -= Icon_MouseLeftButtonUp;
            icon.IconChanged -= OnIconBitmapChanged;
            icon.SetCached(false);                 // 列表重建时立刻释放该图标的位图缓存
            icon.CancelJump();                     // 重建时把残留的弹跳位移归零
            BindingOperations.ClearBinding(icon, IconItem.IconProperty);
            BindingOperations.ClearBinding(icon, IconItem.IsUnavailableProperty);
            DockCanvas.Children.Remove(icon);
        }

        _icons.Clear();

        if (_collection is null)
            return;

        foreach (var item in _collection.Items.Take(_settings.IconCount))
        {
            // 不放 ToolTip：桌面层 NOACTIVATE 窗口上 WPF 的工具提示容易“卡在屏幕上”，
            // 且默认 ToolTip 在深色 Dock 上文字不可见；悬停信息改由设置中心的应用栅格展示。
            var icon = new IconItem
            {
                Item = item,
                CornerRadius = _settings.IconCornerRadius
            };

            icon.SetBinding(IconItem.IconProperty, new Binding(nameof(AppItem.Icon))
            {
                Source = item,
                Mode = BindingMode.OneWay
            });

            // 失效状态（阶段 8）：目标不存在时图标变灰，条目本身不动
            icon.SetBinding(IconItem.IsUnavailableProperty, new Binding(nameof(AppItem.IsUnavailable))
            {
                Source = item,
                Mode = BindingMode.OneWay
            });

            // 按下/抬起/点击启动统一由 Tray 的那一套手势处理（见 Tray_MouseLeftButtonDown 注释），
            // 这里只挂位图就绪回调。
            icon.IconChanged += OnIconBitmapChanged;

            icon.SetCached(true);          // 命中缓存：放大只走 ScaleTransform，不重绘内容
            icon.SetFastScaling(_fastScaling);

            DockCanvas.Children.Add(icon);
            _icons.Add(icon);
        }

        BuildReflections();
    }

    /// <summary>图标位图异步就绪：只重建该图标对应的反光，不动布局。</summary>
    private void OnIconBitmapChanged(IconItem icon, ImageSource? source)
    {
        var index = _icons.IndexOf(icon);
        if (index < 0) return;

        if (_reflections.Count != _icons.Count || index >= _reflections.Count)
        {
            BuildReflections();
            ApplyMagnification();
            return;
        }

        // 必须“原地替换”，保持 index ↔ icon 严格对应。
        // 旧实现是 RemoveAt(index) + Add 追加到末尾，会把后续反光的索引全部错位，
        // 表现为某个图标的反光被画到别的图标位置（乃至堆在图层原点）。
        var old = _reflections[index];
        var childIndex = ReflectionLayer.Children.IndexOf(old.Element);

        if (old.Element is Image oldImage)
            oldImage.Source = null;

        ReflectionLayer.Children.Remove(old.Element);
        _reflections.RemoveAt(index);

        AddReflectionVisual(index, source);                        // 先追加到末尾

        var fresh = _reflections[_reflections.Count - 1];
        _reflections.RemoveAt(_reflections.Count - 1);
        _reflections.Insert(index, fresh);                         // 再放回它该在的槽位

        ReflectionLayer.Children.Remove(fresh.Element);
        ReflectionLayer.Children.Insert(
            Math.Clamp(childIndex < 0 ? ReflectionLayer.Children.Count : childIndex,
                0, ReflectionLayer.Children.Count),
            fresh.Element);

        var left = Canvas.GetLeft(icon);
        UpdateReflectionGeometry(index, double.IsNaN(left) ? 0 : left, icon.ScaleTransform.ScaleX);
        ApplyMagnification();      // 新反光立即对齐到图标位置（否则会堆在图层原点）
    }

    // ———————————————————— 点击启动 / 拖动手势 ————————————————————

    /// <summary>点击图标启动后，把 z 序压回桌面层（NOACTIVATE 只拦激活，不拦抬升）。</summary>
    private void ReassertAfterLaunch()
    {
        if (_source is null) return;
        _mounter.ReassertDesktopLayer(_source.Handle);
    }

    private void Icon_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not IconItem icon) return;

        _iconPressPoint = e.GetPosition(this);
        _iconPressed = true;
        e.Handled = true;
        ClickTrace.Log($"ICON_MOUSE_DOWN icon={icon.Item?.DisplayName ?? "?"} localDIP=({_iconPressPoint.X:F1},{_iconPressPoint.Y:F1})");
    }

    private void Icon_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {

        if (!_iconPressed)
            return;

        _iconPressed = false;

        var delta = e.GetPosition(this) - _iconPressPoint;
        if (Math.Abs(delta.X) > ClickDragThreshold || Math.Abs(delta.Y) > ClickDragThreshold)
        {
            e.Handled = true;
            return;   // 超过阈值：本轮不做图标拖动，直接吞掉，避免误启动
        }

        ClickTrace.Log($"ICON_MOUSE_UP deltaDIP=({delta.X:F1},{delta.Y:F1}) threshold={ClickDragThreshold} -> {(Math.Abs(delta.X) > ClickDragThreshold || Math.Abs(delta.Y) > ClickDragThreshold ? "drag" : "click")}");

        if (sender is IconItem icon && icon.Item is { } item)
            BeginLaunch(icon, item);

        // 点击会让系统把窗口抬到普通窗口带顶部（NOACTIVATE 只拦激活，不拦抬升），
        // 所以每次点完都要把 z 序压回桌面层，否则 Dock 会浮到所有窗口之上。
        if (_source is not null)
        {
            _mounter.ReassertDesktopLayer(_source.Handle);
        }

        e.Handled = true;
    }

    /// <summary>点击图标：先弹跳，再异步启动；两者不互相等待。</summary>
    private void BeginLaunch(IconItem icon, AppItem item)
    {
        ClickTrace.Log($"BEGIN_LAUNCH app={item.DisplayName} source={item.SourcePath} target={item.TargetPath ?? "-"} args={item.Arguments ?? "-"} kind={item.LaunchKind} jump={_settings.JumpHeight:F1}");

        // 弹跳先发：即使 Process.Start 卡住，图标也已经弹起来了
        icon.PlayJump(_settings.JumpHeight);
        _ = LaunchAsync(icon, item);
    }

    private async Task LaunchAsync(IconItem icon, AppItem item)
    {
        LaunchResult result;
        try
        {
            result = await Task.Run(() => AppLauncher.ActivateOrLaunch(item));
        }
        catch (Exception ex)
        {
            // AppLauncher 内部已兜底，这里只防极端情况：仍然不静默
            result = new LaunchResult(LaunchStatus.Error, $"启动失败：{ex.Message}", ex.Message);
            AppLog.Error($"启动异常 {item.DisplayName}", ex);
        }

        ClickTrace.Log($"LAUNCH_RESULT app={item.DisplayName} kind={item.LaunchKind} status={result.Status} pid={result.ProcessId} message={result.Message} detail={result.Detail}");

        if (result.IsSuccess)
        {
            item.ClearUnavailable();
            AppLog.Info(result.Status == LaunchStatus.Activated
                ? $"已激活：{item.DisplayName}（{result.Message}，pid={result.ProcessId}）"
                : $"启动成功：{item.DisplayName}（{item.LaunchKind}，pid={result.ProcessId}）");
            return;
        }

        if (result.Status == LaunchStatus.NotFound)
            item.MarkUnavailable(result.Message);

        // 失败提示排在弹跳之后：等动画播完再出现，不打断图标动作
        await Task.Delay(TimeSpan.FromMilliseconds(JumpDurationMs + 60));

        if (IsLoaded)
            ShowLaunchFailure(icon, item, result);
    }

    /// <summary>图标上方的轻量失败提示：Popup 不抢焦点、不拦截鼠标，2 秒后自动收起。</summary>
    private void ShowLaunchFailure(IconItem icon, AppItem item, LaunchResult result)
    {
        LaunchToastTitle.Text = item.DisplayName;
        LaunchToastBody.Text = result.Message;

        LaunchToast.PlacementTarget = icon;
        LaunchToast.Placement = PlacementMode.Top;
        LaunchToast.HorizontalOffset = -(ToastWidthGuess - icon.ActualWidth) / 2;

        if (LaunchToast.IsOpen)
            LaunchToast.IsOpen = false;
        LaunchToast.IsOpen = true;

        if (_launchToastTimer is null)
        {
            _launchToastTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _launchToastTimer.Tick += (_, _) =>
            {
                _launchToastTimer?.Stop();
                LaunchToast.IsOpen = false;
            };
        }

        _launchToastTimer.Stop();
        _launchToastTimer.Start();
    }

    // 托盘空白区域：按住左键拖整条 Dock

    private void Tray_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(this);
        ClickTrace.Log($"TRAY_MOUSE_DOWN posDIP=({pos.X:F1},{pos.Y:F1}) locked={_settings.IsPositionLocked} source={(_source is null ? "null" : "ok")}");

        if (_source is null)
        {
            ClickTrace.Log("TRAY_MOUSE_DOWN ignored: _source=null");
            return;
        }

        _dragPending = true;
        _isDragging = false;
        _pressMoved = false;
        _dragStartPoint = pos;
        RefreshWindowScale();

        // 按下时记住落点上的图标：拖动距离没超过阈值就当成“点击启动”，
        // 超过阈值就整条 Dock 跟着走。放大态下图标会长到托盘留白上，所以不能靠图标自己处理按下，
        // 否则托盘留白区永远按不到、Dock 拖不动（阶段 7 修正）。
        //
        // 阶段 9 修复：位置锁定只禁止拖动，不能连点击启动/弹跳一起禁掉。
        // 旧代码 `if (_settings.IsPositionLocked) return;` 会在锁定后让 _pressIcon 永远为空，
        // 表现为“点击有命中日志，但没有任何启动/弹跳”——这正是本机 settings.json 里 DockLocked=True 时的现象。
        _pressIcon = HitIconAt(e.GetPosition(RootGrid));
        ClickTrace.Log($"TRAY_MOUSE_DOWN armed icon={(_pressIcon?.Item?.DisplayName ?? "none")} locked={_settings.IsPositionLocked}");

        if (!_settings.IsPositionLocked)
        {
            _dragStartCursor = DockInterop.GetCursorPosition();
            _dragStartRect = DockInterop.GetWindowRectSafe(_source.Handle);
        }
        else
        {
            ClickTrace.Log("TRAY_MOUSE_DOWN locked: drag disabled, click still armed");
        }

        RootGrid.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>在 RootGrid 坐标系里命中图标（放大后图标会越过布局框，必须用命中测试而不是算坐标）。</summary>
    private IconItem? HitIconAt(Point pointInRootGrid)
    {
        var hit = RootGrid.InputHitTest(pointInRootGrid) as DependencyObject;
        return FindAncestorIcon(hit);
    }

    private void Tray_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragPending || e.LeftButton != MouseButtonState.Pressed || _source is null)
            return;

        var local = e.GetPosition(this) - _dragStartPoint;

        if (!_isDragging && !_pressMoved)
        {
            if (Math.Abs(local.X) <= ClickDragThreshold && Math.Abs(local.Y) <= ClickDragThreshold)
                return;

            _pressMoved = true;

            if (_settings.IsPositionLocked)
            {
                // 锁定：不移动窗口，但“超过 4DIP”仍然取消这次点击，避免按住图标甩一圈松手还启动
                ClickTrace.Log($"PRESS_MOVED locked deltaDIP=({local.X:F1},{local.Y:F1}) threshold={ClickDragThreshold} -> click cancelled");
                return;
            }

            // 超过 4px 才进入拖动；拖动期间暂停放大计算（阶段 4 的 Rendering 回调看 IsDragging）
            _isDragging = true;
            ClickTrace.Log($"DRAG_START deltaDIP=({local.X:F1},{local.Y:F1}) threshold={ClickDragThreshold}");
        }

        if (_settings.IsPositionLocked)
            return;

        // 位移必须用屏幕坐标算：窗口自身在移动，用窗口内相对坐标会自反馈来回抖
        var cursor = DockInterop.GetCursorPosition();
        SetDockScreenPosition(
            _dragStartRect.Left + (cursor.X - _dragStartCursor.X),
            _dragStartRect.Top + (cursor.Y - _dragStartCursor.Y));
    }

    private void Tray_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var icon = _pressIcon;
        var wasDragging = _isDragging || _pressMoved;
        _pressIcon = null;
        _pressMoved = false;

        ClickTrace.Log($"TRAY_MOUSE_UP icon={(icon?.Item?.DisplayName ?? "none")} wasDragging={wasDragging} locked={_settings.IsPositionLocked}");

        EndDrag();
        e.Handled = true;

        // 没拖动 = 一次点击；落在图标上就启动它（原来由 IconItem 自己的按下/抬起身份处理）
        if (!wasDragging && icon is not null && icon.Item is { } item)
        {
            ClickTrace.Log($"CLICK -> BeginLaunch app={item.DisplayName} source={item.SourcePath} kind={item.LaunchKind}");
            BeginLaunch(icon, item);
            ReassertAfterLaunch();     // 点击后立刻把 z 序压回桌面层（与启动结果无关）
        }
    }

    private void Tray_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _pressIcon = null;
        _pressMoved = false;
        EndDrag();
    }

    private void EndDrag()
    {
        if (!_dragPending)
            return;

        _dragPending = false;
        RootGrid.ReleaseMouseCapture();

        if (!_isDragging)
            return;

        _isDragging = false;

        // 拖动期间弹簧被跳过：松手后一次性对齐到静止态，避免拖完图标乱弹
        _pointerInside = false;
        _zoomAmplitude = 0;
        _springAccumulator = 0;
        ApplyMagnification();

        var cursorEnd = DockInterop.GetCursorPosition();
        var rectEnd = _source is null ? default : DockInterop.GetWindowRectSafe(_source.Handle);

        SnapToWorkAreaEdges();
        SavePlacement();
        AppLog.Info($"拖动结束：({_screenX},{_screenY})（松手光标=({cursorEnd.X},{cursorEnd.Y}) 窗口={DockInterop.RectWidth(rectEnd)}x{DockInterop.RectHeight(rectEnd)})");

        // 拖动/移动后系统可能重置 z 序，这里重新压回桌面层
        if (_source is not null)
        {
            _mounter.ReassertDesktopLayer(_source.Handle);
        }
    }

    // ———————————————————— 位置（统一屏幕坐标） ————————————————————

    /// <summary>外部只用屏幕（物理像素）坐标，内部按挂载模式做坐标转换。</summary>
    public void SetDockScreenPosition(int x, int y)
    {
        if (_source is null)
            return;

        var target = new PointInt32(x, y);

        if (_mounter.IsChildMode && _mounter.ParentHwnd != IntPtr.Zero)
            target = DockInterop.ScreenToClientPoint(_mounter.ParentHwnd, target);


        DockInterop.MoveTo(_source.Handle, target.X, target.Y);

        _screenX = x;
        _screenY = y;
        _hasExplicitPosition = true;

    }

    private void RestorePositionOrDefault()
    {
        if (!_settings.HasStoredPosition)
        {
            AppLog.Info("无保存位置，使用主屏默认居中贴底");
            MoveToDefaultPosition();
            return;
        }

        var savedX = _settings.LastScreenX;
        var savedY = _settings.LastScreenY;
        var monitor = DockInterop.GetMonitorForPoint(savedX, savedY);

        // 1) 保存的显示器是否还在（副屏拔掉后这里会落到主屏，DeviceName 不匹配 → 回默认）
        if (!string.IsNullOrEmpty(_settings.LastMonitorDevice)
            && !string.Equals(monitor.DeviceName, _settings.LastMonitorDevice, StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Warn($"保存的显示器 {_settings.LastMonitorDevice} 不存在（当前 {monitor.DeviceName}），回退默认位置");
            MoveToDefaultPosition();
            return;
        }

        var work = monitor.WorkArea;
        var scale = WindowScale;

        // 2) DPI 变化明显时按比例修正坐标（以工作区左上角为锚点，保持相对位置）
        if (_settings.LastDpi > 0 && Math.Abs(scale - _settings.LastDpi) / _settings.LastDpi > 0.15)
        {
            var ratio = scale / _settings.LastDpi;
            savedX = (int)Math.Round(work.Left + (savedX - work.Left) * ratio);
            savedY = (int)Math.Round(work.Top + (savedY - work.Top) * ratio);
            AppLog.Info($"DPI {_settings.LastDpi:F2} → {scale:F2}，位置按比例修正为 ({savedX},{savedY})");
        }

        // 3) 坐标必须与当前工作区有交集，否则视为非法（比如分辨率变化后跑到屏幕外）
        var width = (int)Math.Round(Width * scale);
        var height = (int)Math.Round(Height * scale);
        if (width <= 0 || height <= 0
            || savedX + width <= work.Left || savedX >= work.Right
            || savedY + height <= work.Top || savedY >= work.Bottom)
        {
            AppLog.Warn($"保存位置 ({savedX},{savedY}) 不在工作区内，回退默认位置");
            MoveToDefaultPosition();
            return;
        }

        SetDockScreenPosition(savedX, savedY);
        ClampPositionToWorkArea();
        AppLog.Info($"恢复位置 ({_screenX},{_screenY}) @ {monitor.DeviceName}（{DockInterop.WorkWidth(monitor)}×{work.Bottom - work.Top}）");
    }

    private void MoveToDefaultPosition()
    {
        // 用主屏物理工作区 + 自校准比例算尺寸，保证落在工作区内且底部留 20 DIP 边距
        var monitor = DockInterop.GetPrimaryMonitor();
        var work = monitor.WorkArea;
        var scale = WindowScale;

        var width = (int)Math.Round(Width * scale);
        var height = (int)Math.Round(Height * scale);
        var margin = (int)Math.Round(20 * scale);

        var x = work.Left + Math.Max(0, (DockInterop.WorkWidth(monitor) - width) / 2);
        var y = work.Bottom - height - margin;

        SetDockScreenPosition(x, y);
    }

    public void ResetToDefaultPosition()
    {
        MoveToDefaultPosition();
        SavePlacement();
    }

    private void ClampPositionToWorkArea()
    {
        var scale = WindowScale;
        var width = (int)Math.Round(Width * scale);
        var height = (int)Math.Round(Height * scale);
        if (width <= 0 || height <= 0)
            return;

        var monitor = DockInterop.GetMonitorForPoint(_screenX + width / 2, _screenY + height / 2);
        var work = monitor.WorkArea;

        var maxX = Math.Max(work.Left, work.Right - width);
        var maxY = Math.Max(work.Top, work.Bottom - height);

        var x = Math.Min(Math.Max(_screenX, work.Left), maxX);
        var y = Math.Min(Math.Max(_screenY, work.Top), maxY);

        if (x != _screenX || y != _screenY)
            SetDockScreenPosition(x, y);
    }

    private void SnapToWorkAreaEdges()
    {
        var scale = WindowScale;
        var width = (int)Math.Round(Width * scale);
        var height = (int)Math.Round(Height * scale);

        var monitor = DockInterop.GetMonitorForPoint(_screenX + width / 2, _screenY + height / 2);
        var work = monitor.WorkArea;

        var snap = (int)Math.Round(SnapDistance * scale);
        var margin = (int)Math.Round(SnapMargin * scale);

        var x = _screenX;
        var y = _screenY;

        if (Math.Abs(_screenX - work.Left) < snap)
            x = work.Left + margin;
        else if (Math.Abs(work.Right - (_screenX + width)) < snap)
            x = work.Right - width - margin;

        if (Math.Abs(_screenY - work.Top) < snap)
            y = work.Top + margin;
        else if (Math.Abs(work.Bottom - (_screenY + height)) < snap)
            y = work.Bottom - height - margin;

        if (x != _screenX || y != _screenY)
            SetDockScreenPosition(x, y);
    }

    private void SavePlacement()
    {
        var monitor = DockInterop.GetMonitorForPoint(_screenX + 10, _screenY + 10);
        _settings.StorePosition(_screenX, _screenY, monitor.DeviceName, WindowScale);
    }

    // ———————————————————— 托盘菜单 ————————————————————

    private void ResetPositionMenu_Click(object sender, RoutedEventArgs e) => ResetToDefaultPosition();

    private void OpenSettingsMenu_Click(object sender, RoutedEventArgs e)
    {
        var window = App.SettingsWindow;
        if (window is null) return;

        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>窗口失活（被普通窗口抢焦点）时停掉 Rendering 回调，HighRefresh 也一样暂停。</summary>
    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        _windowActive = false;
        StopMagnification();
    }

    /// <summary>重新激活：高性能模式下立刻把常驻渲染接回来（Normal 保持空闲）。</summary>
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _windowActive = true;

        if (_global.PerformanceMode == DockPerformanceMode.HighRefresh)
            SyncPerformanceMode();
    }

    private void ExitMenu_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
            app.RequestShutdown();
        else
            Application.Current?.Shutdown();
    }

    /// <summary>
    /// 窗口坐标空间与 DIP 之间的比例，由“实际窗口矩形宽度 / 当前 DIP 宽度”自校准。
    /// 不依赖 VisualTreeHelper.GetDpi：本机存在系统 DPI 上报与合成比例不一致的情况，
    /// 用实测比例才保证拖拽位移、留白换算与 GetWindowRect / GetMonitorInfo 处于同一坐标空间。
    /// </summary>
    private double WindowScale { get; set; } = 1.0;

    private void RefreshWindowScale()
    {
        if (_source is null || Width <= 0)
            return;

        RefreshWindowScaleFrom(Width);
    }

    /// <summary>dipWidth 必须是当前窗口矩形所对应的那个 DIP 宽度，否则比例会算错。</summary>
    private void RefreshWindowScaleFrom(double dipWidth)
    {
        if (_source is null || dipWidth <= 0)
            return;

        var rect = DockInterop.GetWindowRectSafe(_source.Handle);
        var rectWidth = DockInterop.RectWidth(rect);
        if (rectWidth > 0)
            WindowScale = rectWidth / dipWidth;
    }
}

























