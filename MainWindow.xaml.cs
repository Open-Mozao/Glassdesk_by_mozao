using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GlassDesk.Controls;
using GlassDesk.Dialogs;
using GlassDesk.Interop;
using GlassDesk.Models;
using GlassDesk.Services;

namespace GlassDesk;

public partial class MainWindow : Window
{
    private const int WmEraseBkgnd = 0x0014;
    private const int WmGetMinMaxInfo = 0x0024;
    private const string AppDragFormat = "GlassDesk.AppItem";

    private static readonly string[] SupportedDropExtensions = [".lnk", ".exe"];

    private readonly ShellIconService _shell = new();
    private readonly Workspace _workspace;

    private HwndSource? _hwndSource;

    /// <summary>正在重命名的分组（重命名条打开时非空）。</summary>
    private Collection? _renaming;

    /// <summary>当前订阅了 Items.CollectionChanged / DirtyChanged 的分组。</summary>
    private Collection? _watchedCollection;

    private Collection? _activeUiCollection;
    private CollectionGroup? _activeUiGroup;
    private bool _suppressSelection;
    private bool _isClosingPrompt;

    private AppItem? _dragItem;
    private Point _dragStartPoint;
    private InsertionAdorner? _dropAdorner;

    public MainWindow(Workspace workspace)
    {
        InitializeComponent();

        _workspace = workspace;
        DataContext = workspace;

        _activeUiGroup = workspace.SelectedGroup;
        _activeUiCollection = workspace.SelectedCollection;

        StateChanged += (_, _) =>
        {
            UpdateWindowStateVisuals();
            if (WindowState == WindowState.Minimized)
                ReleaseVisualCaches();
        };
        Loaded += OnLoaded;
        Closing += OnClosing;

        // 开机启动开关：勾选即写注册表，写失败立刻回退缩略，避免 UI 与真实状态脱节
        _workspace.Global.PropertyChanged += OnGlobalSettingsChanged;
        _workspace.PropertyChanged += OnWorkspaceChanged;
    }

    private void OnGlobalSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GlobalSettings.IsAutoStartEnabled))
        {
            UpdateSaveStatus();
            return;
        }

        var wanted = _workspace.Global.IsAutoStartEnabled;
        if (AutoStartService.SetEnabled(wanted))
        {
            AppLog.Info($"开机启动 → {(wanted ? "已写入 Run（" + AutoStartService.ExecutablePath + "）" : "已移除 Run 值")}");
            UpdateSaveStatus();
            return;
        }

        _workspace.Global.IsAutoStartEnabled = !wanted;   // 注册表不可写 → 回滚 UI
        StatusText.Text = "开机启动设置失败：注册表不可写";
        UpdateSaveStatus();
    }

    private void OnWorkspaceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Workspace.GlobalDirty) or nameof(Workspace.HasUnsavedChanges))
            UpdateSaveStatus();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RestoreSettingsWindowPosition();
        EnsureVisibleOnScreen();
        ApplySettingsGlass();
        UpdateSelectionState();
        UpdateSaveStatus();
        StartPerfReadout();
    }

    private void RestoreSettingsWindowPosition()
    {
        var global = _workspace.Global;
        if (!global.HasSettingsWindowPosition)
            return;

        if (global.SettingsWindowWidth >= MinWidth && global.SettingsWindowHeight >= MinHeight)
        {
            Width = global.SettingsWindowWidth;
            Height = global.SettingsWindowHeight;
        }

        Left = global.SettingsWindowLeft;
        Top = global.SettingsWindowTop;
    }

    private void CaptureSettingsWindowPosition()
    {
        if (WindowState != WindowState.Normal)
            return;

        var global = _workspace.Global;
        global.SettingsWindowLeft = Left;
        global.SettingsWindowTop = Top;
        global.SettingsWindowWidth = Width;
        global.SettingsWindowHeight = Height;
        global.HasSettingsWindowPosition = true;
    }

    // —— 阶段 8：实测帧率读数（每秒一次，只读 DockWindow 的滑动窗口值，不落盘） ——
    private DispatcherTimer? _perfTimer;

    private void StartPerfReadout()
    {
        if (_perfTimer is not null) return;

        _perfTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };

        _perfTimer.Tick += (_, _) => UpdatePerfReadout();
        _perfTimer.Start();
        UpdatePerfReadout();
    }

    private void UpdatePerfReadout()
    {
        if (PerfFpsText is null) return;

        var dock = App.Dock;
        if (dock is null)
        {
            PerfFpsText.Text = "实测 —";
            return;
        }

        var hz = _workspace.Global.DisplayRefreshRate;
        var hw = hz > 0 ? $"{hz}Hz" : "未知刷新率";
        PerfFpsText.Text = $"实测 {dock.CurrentFps:F0}fps · {dock.PerformanceSummary} · 硬件 {hw}";
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var app = Application.Current as App;

        if (app is null || !app.IsShuttingDown)
        {
            if (!ConfirmLeaveCurrent("关闭设置中心"))
            {
                e.Cancel = true;
                return;
            }

            e.Cancel = true;
            Hide();
            return;
        }

        // 退出应用：应用层已经 Flush，这里只把设置窗口位置写进全局快照。
        CaptureSettingsWindowPosition();
        ReleaseVisualCaches();
        _shell.Dispose();
    }

    /// <summary>Dock 挂载状态回显（路线 / Progman / DefView / 命中 / z 序）。</summary>
    public void UpdateDockStatus(string text) => DockMountText.Text = text;

    private void ResetDockPosition_Click(object sender, RoutedEventArgs e)
        => App.Dock?.ResetToDefaultPosition();

    private void ExitApp_Click(object sender, RoutedEventArgs e)
        => (Application.Current as App)?.RequestShutdown();

    /// <summary>
    /// CenterScreen 在显示器指标异常（远程会话、DPI 变更、多屏热插拔）时可能把窗口放到工作区之外，
    /// 这里做一次兜底：只要窗口与工作区没有足够交集，就把它拉回可见区域。
    /// </summary>
    private void EnsureVisibleOnScreen()
    {
        var work = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;

        var minVisible = 120.0;

        var intersects =
            Left + width > work.Left + minVisible &&
            Left < work.Right - minVisible &&
            Top + 40 > work.Top &&
            Top < work.Bottom - 40;

        if (intersects) return;

        Left = Math.Max(work.Left, Math.Min(Left, work.Right - width));
        Top = Math.Max(work.Top, Math.Min(Top, work.Bottom - height));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
        if (_hwndSource is null)
        {
            StatusText.Text = "界面已就绪";
            return;
        }

        // 关键一步：让 WPF 的合成表面按像素 Alpha 输出，
        // 否则 DWM 材质会被一层不透明的背景色盖住。
        if (_hwndSource.CompositionTarget is { } compositionTarget)
            compositionTarget.BackgroundColor = Colors.Transparent;

        _hwndSource.AddHook(WndProc);

        DwmInterop.SetInt32(_hwndSource.Handle, DwmInterop.AttributeUseImmersiveDarkMode,
            ThemeService.IsLightTheme ? 0 : 1);

        // 真正的材质在 Show 之后的 OnLoaded 里应用；这里只保证初始表面是透明的，
        // 不能让美化时的 SurfaceFallback 把 DWM 背景盖成不透明深色。
        FallbackSurface.Background = Brushes.Transparent;
        StatusDot.Fill = LookupBrush("StatusOk");
        StatusText.Text = "界面已就绪";
        UpdateWindowStateVisuals();
    }

    /// <summary>
    /// 设置中心专用：优先恢复系统 Acrylic；失败只铺 60% 半透明底色，绝不铺不透明黑。
    /// 不改 Dock/Tray 的任何属性。
    /// </summary>
    private void ApplySettingsGlass()
    {
        var handle = _hwndSource?.Handle ?? IntPtr.Zero;
        var backend = WindowAcrylicInterop.Apply(handle, ThemeService.IsLightTheme);

        switch (backend)
        {
            case GlassBackend.Acrylic:
                FallbackSurface.Background = Brushes.Transparent;
                FallbackNoise.Opacity = 0;
                GlassBackendText.Text = "窗口背景：系统 Acrylic";
                AppLog.Info("设置中心背景：系统 Acrylic 已启用");
                break;

            case GlassBackend.Mica:
                FallbackSurface.Background = Brushes.Transparent;
                FallbackNoise.Opacity = 0;
                GlassBackendText.Text = "窗口背景：系统 Mica / Acrylic 回退";
                AppLog.Info("设置中心背景：SetWindowCompositionAttribute 不可用，已启用 DWM 系统背景");
                break;

            default:
                // 两者都不可用时的可读性兜底：60% 半透明色调 + 低强度噪点，不是灰色实体底。
                var fallback = ThemeService.IsLightTheme
                    ? Color.FromArgb(0x78, 0xF3, 0xF3, 0xF6)
                    : Color.FromArgb(0x78, 0x1B, 0x1B, 0x20);
                FallbackSurface.Background = new SolidColorBrush(fallback);
                FallbackNoise.Background = CreateFallbackNoiseBrush();
                FallbackNoise.Opacity = 0.07;
                GlassBackendText.Text = "窗口背景：模拟玻璃（当前系统未启用系统模糊）";
                AppLog.Warn("设置中心背景：Acrylic/Mica 均不可用，使用 47% 半透明模拟玻璃 + 噪点");
                break;
        }

        StatusDot.Fill = LookupBrush("StatusOk");
        StatusText.Text = "界面已就绪";
    }

    /// <summary>模拟玻璃兜底的 64×64 低强度白色噪点，生成一次即可。</summary>
    private static Brush CreateFallbackNoiseBrush()
    {
        const int size = 64;
        const int stride = size * 4;
        var pixels = new byte[stride * size];
        var random = new Random(20261129);

        for (var i = 0; i < pixels.Length; i += 4)
        {
            var v = random.Next(0, 22);
            pixels[i] = 255;
            pixels[i + 1] = 255;
            pixels[i + 2] = 255;
            pixels[i + 3] = (byte)(v > 10 && random.Next(0, 3) == 0 ? v : v / 3);
        }

        var bitmap = BitmapSource.Create(
            size, size, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();

        var brush = new ImageBrush(bitmap)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, size, size),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        };
        brush.Freeze();
        return brush;
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement item || item.Tag is not string tag) return;
        ShowSection(tag);
    }

    /// <summary>左侧导航切换分区（Dock 形态 / 玻璃外观 / 交互与动画 / 应用管理 / 高级与性能）。</summary>
    private void ShowSection(string tag)
    {
        if (SectionDock == null) return;

        SectionDock.Visibility = tag == "dock" ? Visibility.Visible : Visibility.Collapsed;
        SectionGlass.Visibility = tag == "glass" ? Visibility.Visible : Visibility.Collapsed;
        SectionMotion.Visibility = tag == "motion" ? Visibility.Visible : Visibility.Collapsed;
        SectionApps.Visibility = tag == "apps" ? Visibility.Visible : Visibility.Collapsed;
        SectionAdvanced.Visibility = tag == "advanced" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "apps")
        {
            RefreshEmptyHint();
            UpdateSelectionState();
        }
    }


    private Brush LookupBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;

    private void ResetGroupDefault_Click(object sender, RoutedEventArgs e)
    {
        var collection = _workspace.SelectedCollection;
        if (collection is null)
        {
            StatusText.Text = "请先选择一个分组";
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"确定恢复分组“{collection.Name}”的外观与交互动画默认参数吗？\n该分组的应用列表和 Dock 位置不会丢失，其他分组不受影响。",
            "恢复本分组默认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
            return;

        collection.Settings.ResetToDefault();
        collection.MarkDirty();
        UpdateSaveStatus();
        StatusText.Text = "本分组外观与交互已恢复默认，待保存";
        AppLog.Info($"恢复本分组默认：{collection.Name}（应用列表、位置、其他分组未改动）");
    }

    private void SaveCurrent_Click(object sender, RoutedEventArgs e)
    {
        var collection = _workspace.SelectedCollection;
        if (collection is null) return;

        (Application.Current as App)?.SaveSettingsNow(collection);
        UpdateSaveStatus();
        StatusText.Text = $"已保存：{collection.Name}";
        AppLog.Info($"保存当前分组：{collection.Name}");
    }

    private bool ConfirmLeaveCurrent(string reason)
    {
        if (_isClosingPrompt)
            return true;

        var current = _workspace.SelectedCollection;
        if (current is null || (!current.IsDirty && !_workspace.GlobalDirty))
            return true;

        _isClosingPrompt = true;
        try
        {
            var dialog = new UnsavedChangesDialog(
                $"{reason}：当前分组“{current.Name}”有未保存修改。\n保存后继续、丢弃修改后继续，或取消留在当前分组。")
            {
                Owner = this
            };

            dialog.ShowDialog();

            switch (dialog.Choice)
            {
                case UnsavedChoice.Save:
                    (Application.Current as App)?.SaveSettingsNow(current);
                    UpdateSaveStatus();
                    return true;

                case UnsavedChoice.Discard:
                    current.RestoreSnapshot();
                    _workspace.RestoreGlobalSnapshot();
                    UpdateSelectionState();
                    UpdateSaveStatus();
                    StatusText.Text = "已丢弃当前分组的未保存修改";
                    return true;

                default:
                    return false;
            }
        }
        finally
        {
            _isClosingPrompt = false;
        }
    }

    private void UpdateSaveStatus()
    {
        var current = _workspace.SelectedCollection;
        var dirty = current?.IsDirty == true || _workspace.GlobalDirty;

        ActiveCollectionNameText.Text = current?.Name ?? "未选择分组";
        SaveStateText.Text = dirty ? "有未保存修改" : "已保存";
        SaveStateBadge.Background = LookupBrush(dirty ? "AccentPillBackground" : "TileGlyphBackground");
        SaveStateText.Foreground = LookupBrush(dirty ? "AccentText" : "TextSecondary");
        SaveCurrentButton.IsEnabled = current is not null && dirty;
        ResetGroupDefaultButton.IsEnabled = current is not null;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaxRestoreButton_Click(object sender, RoutedEventArgs e)
        => ToggleMaximize();

    private void CloseButton_Click(object sender, RoutedEventArgs e)
        => Close();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateWindowStateVisuals()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaxRestoreGlyph.Text = maximized ? "\uE923" : "\uE922";
        MaxRestoreButton.ToolTip = maximized ? "还原" : "最大化";
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            e.Handled = true;
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed) return;

        if (WindowState == WindowState.Maximized)
            RestoreFromMaximizedForDrag(e);

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 拖拽被系统提前结束（左键在 DragMove 前松开），无需处理
        }

        e.Handled = true;
    }

    /// <summary>最大化状态下直接拖动：还原窗口并让光标保持原来的相对位置。</summary>
    private void RestoreFromMaximizedForDrag(MouseButtonEventArgs e)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var screenPoint = PointToScreen(e.GetPosition(this));
        var pointerX = screenPoint.X / dpi.DpiScaleX;
        var pointerY = screenPoint.Y / dpi.DpiScaleY;

        var relativeX = ActualWidth > 0 ? e.GetPosition(this).X / ActualWidth : 0.5;
        var restoreWidth = RestoreBounds.Width > 0 ? RestoreBounds.Width : Width;

        WindowState = WindowState.Normal;
        Left = pointerX - restoreWidth * Math.Clamp(relativeX, 0.15, 0.85);
        Top = pointerY - 26;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmEraseBkgnd:
                // 抑制用背景色擦除客户区，避免首帧与缩放时闪白
                handled = true;
                return new IntPtr(1);

            case WmGetMinMaxInfo:
                ApplyWorkAreaMaxBounds(hwnd, lParam);
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// 无边框玻璃窗口最大化时会多出不可见的玻璃边框（约 7~8px，四边溢出屏幕）。
    /// 这里把最大化尺寸钳制到显示器工作区。
    /// </summary>
    private void ApplyWorkAreaMaxBounds(IntPtr hwnd, IntPtr lParam)
    {
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var monitor = Win32Interop.GetNearestMonitor(hwnd);
        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };

        if (!Win32Interop.TryGetMonitorInfo(monitor, ref monitorInfo))
            return;

        var work = monitorInfo.WorkArea;
        var screen = monitorInfo.Monitor;

        info.MaxPosition = new PointInt32(work.Left - screen.Left, work.Top - screen.Top);
        info.MaxSize = new PointInt32(work.Right - work.Left, work.Bottom - work.Top);
        info.MaxTrackSize = info.MaxSize;

        var dpi = VisualTreeHelper.GetDpi(this);
        var minTrackWidth = (int)(MinWidth * dpi.DpiScaleX);
        var minTrackHeight = (int)(MinHeight * dpi.DpiScaleY);

        // DPI 与窗口实际像素尺寸不同步时（远程会话、虚拟显示器、会话中途换屏），
        // 按 DIP 换算出的最小尺寸可能比当前窗口还大，会被系统判定为“无法缩放”，
        // 所以这里再与当前实际尺寸取一次较小值。
        if (Win32Interop.TryGetWindowRect(hwnd, out var current))
        {
            minTrackWidth = Math.Min(minTrackWidth, Math.Max(240, current.Right - current.Left));
            minTrackHeight = Math.Min(minTrackHeight, Math.Max(180, current.Bottom - current.Top));
        }

        info.MinTrackSize = new PointInt32(minTrackWidth, minTrackHeight);

        Marshal.StructureToPtr(info, lParam, false);
    }

    // ------------------------------------------------------------------
    // 阶段 2：分组 / 标签页 / 拖放 / 异步图标
    // ------------------------------------------------------------------

    private void GroupTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => HandleSelectionChanged();

    private void CollectionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => HandleSelectionChanged();

    /// <summary>
    /// WPF 的 Selector 会先改绑定值再发 SelectionChanged，所以这里先提示、取消时再回滚选中项。
    /// 标签页切换与分组切换都走同一条路径，避免漏提示。
    /// </summary>
    private void HandleSelectionChanged()
    {
        if (_suppressSelection)
        {
            UpdateSelectionState();
            return;
        }

        var targetGroup = _workspace.SelectedGroup;
        var target = _workspace.SelectedCollection;

        if (ReferenceEquals(targetGroup, _activeUiGroup) &&
            ReferenceEquals(target, _activeUiCollection))
        {
            UpdateSelectionState();
            return;
        }

        if (!ConfirmLeaveCurrent("切换分组"))
        {
            RevertSelection();
            return;
        }

        _activeUiGroup = targetGroup;
        _activeUiCollection = target;
        UpdateSelectionState();
    }

    private void RevertSelection()
    {
        _suppressSelection = true;
        try
        {
            if (_activeUiGroup is not null && _workspace.Groups.Contains(_activeUiGroup))
            {
                _workspace.SelectedGroup = _activeUiGroup;
                if (_activeUiCollection is not null && _activeUiGroup.Collections.Contains(_activeUiCollection))
                    _activeUiGroup.SelectedCollection = _activeUiCollection;
            }
            else if (_workspace.Groups.Count > 0)
            {
                _workspace.SelectedGroup = _workspace.Groups[0];
            }
        }
        finally
        {
            _suppressSelection = false;
        }

        UpdateSelectionState();
    }

    /// <summary>选中状态变化后的统一刷新：按钮可用性、空占位、缓存释放、dirty 订阅。</summary>
    private void UpdateSelectionState()
    {
        var collection = _workspace.SelectedCollection;

        if (!ReferenceEquals(_watchedCollection, collection))
        {
            if (_watchedCollection is not null)
            {
                _watchedCollection.Items.CollectionChanged -= OnCurrentCollectionItemsChanged;
                _watchedCollection.DirtyChanged -= OnCurrentCollectionDirtyChanged;
            }

            _watchedCollection = collection;

            if (_watchedCollection is not null)
            {
                _watchedCollection.Items.CollectionChanged += OnCurrentCollectionItemsChanged;
                _watchedCollection.DirtyChanged += OnCurrentCollectionDirtyChanged;
            }

            ReleaseVisualCaches();
        }

        var hasCollection = collection is not null;
        RenameButton.IsEnabled = hasCollection;
        DeleteButton.IsEnabled = hasCollection;

        RefreshEmptyHint();
        UpdateSaveStatus();
    }

    private void OnCurrentCollectionItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        RefreshEmptyHint();
        UpdateSaveStatus();
    }

    private void OnCurrentCollectionDirtyChanged(object? sender, EventArgs e) => UpdateSaveStatus();

    private void RefreshEmptyHint()
    {
        var collection = _workspace.SelectedCollection;

        if (collection is null)
        {
            EmptyHint.Text = _workspace.SelectedGroup is null ? "先新建一个标签页" : "先新建一个分组";
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }

        EmptyHint.Text = "把桌面 / 开始菜单里的 .lnk 或 .exe 拖到这里";
        EmptyHint.Visibility = collection.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 设置中心隐藏 / 最小化 / 切换分组时的统一收尾入口：
    /// 释放应用栅格上的 BitmapCache，避免常驻句柄。阶段 2 的“分组面板常驻窗口”已删除，这里是唯一残留的收尾职责。
    /// </summary>
    private void ReleaseVisualCaches()
    {
        if (AppsHost is null) return;
        ClearBitmapCaches(AppsHost);
    }

    private static void ClearBitmapCaches(DependencyObject root)
    {
        if (root is UIElement { CacheMode: not null } element)
            element.CacheMode = null;

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            ClearBitmapCaches(VisualTreeHelper.GetChild(root, i));
    }

    private void NewGroupButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmLeaveCurrent("新建标签页"))
            return;

        _workspace.AddGroup($"标签页 {_workspace.Groups.Count + 1}");
        _activeUiGroup = _workspace.SelectedGroup;
        _activeUiCollection = _workspace.SelectedCollection;
        UpdateSelectionState();
    }

    private async void ResetDefaultGroup_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmLeaveCurrent("恢复默认分组"))
            return;

        var answer = MessageBox.Show(
            this,
            "当前标签页的分组和图标将被替换为 8 个系统应用，其他标签页保留。\n确定继续吗？",
            "恢复默认分组",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
            return;

        var system = _workspace.ResetSelectedGroupToSystemDefaults();
        _activeUiGroup = _workspace.SelectedGroup;
        _activeUiCollection = system;
        RefreshEmptyHint();
        UpdateSelectionState();
        StatusText.Text = "正在载入系统应用图标…";

        try
        {
            await WorkspaceLoader.HydrateCollectionIconsAsync(system, _shell);
            system.MarkDirty();
            UpdateSaveStatus();
            StatusText.Text = "已恢复默认分组，待保存";
            AppLog.Info("恢复默认分组：当前标签页已替换为 8 个系统应用，其他标签页保留");
        }
        catch (Exception ex)
        {
            StatusText.Text = "默认分组已恢复，但图标载入失败";
            AppLog.Warn($"恢复默认分组后补图标失败：{ex.Message}");
        }
    }

    private void NewCollectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmLeaveCurrent("新建分组"))
            return;

        var group = _workspace.SelectedGroup ?? _workspace.AddGroup("标签页 1");
        var collection = _workspace.AddCollection($"新分组 {group.Collections.Count + 1}");
        _activeUiGroup = _workspace.SelectedGroup;
        _activeUiCollection = collection;
        UpdateSelectionState();
        BeginRename(collection);
    }

    private void RenameButton_Click(object sender, RoutedEventArgs e)
        => BeginRename(_workspace.SelectedCollection);

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        var group = _workspace.SelectedGroup;
        var collection = group?.SelectedCollection;
        if (group is null || collection is null) return;

        if (!ConfirmLeaveCurrent("删除分组"))
            return;

        if (collection.Count > 0)
        {
            var answer = MessageBox.Show(
                this,
                $"删除分组“{collection.Name}”及其中 {collection.Count} 个图标？",
                "GlassDesk",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes) return;
        }

        var index = group.Collections.IndexOf(collection);
        group.Collections.Remove(collection);
        group.SelectedCollection = group.Collections.Count == 0
            ? null
            : group.Collections[Math.Min(index, group.Collections.Count - 1)];

        _activeUiGroup = _workspace.SelectedGroup;
        _activeUiCollection = _workspace.SelectedCollection;
        UpdateSelectionState();
    }

    private void BeginRename(Collection? collection)
    {
        if (collection is null) return;

        _renaming = collection;
        RenameBox.Text = collection.Name;
        RenameBar.Visibility = Visibility.Visible;
        RenameBox.Focus();
        RenameBox.SelectAll();
    }

    private void CommitRename()
    {
        if (_renaming is null)
        {
            EndRename();
            return;
        }

        var name = RenameBox.Text.Trim();
        if (name.Length > 0)
            _renaming.Name = name;

        EndRename();
    }

    private void EndRename()
    {
        _renaming = null;
        RenameBar.Visibility = Visibility.Collapsed;
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitRename();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndRename();
            e.Handled = true;
        }
    }

    private void RenameOk_Click(object sender, RoutedEventArgs e) => CommitRename();

    private void RenameCancel_Click(object sender, RoutedEventArgs e) => EndRename();

    // ------------------------------------------------------------------
    // 应用管理：删除 / 拖拽排序
    // ------------------------------------------------------------------

    private void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        if (sender is not Button { Tag: AppItem item })
            return;

        var collection = _workspace.SelectedCollection;
        if (collection is null || !collection.Items.Contains(item))
            return;

        collection.Items.Remove(item);
        collection.MarkDirty();
        RefreshEmptyHint();
        UpdateSaveStatus();
        StatusText.Text = $"已从“{collection.Name}”删除：{item.DisplayName}";
    }

    private void AppsHost_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragItem = null;

        // 删除按钮自己处理点击，不进入拖拽候选
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;

        var item = FindAppItem(e.OriginalSource as DependencyObject);
        if (item is null)
            return;

        _dragItem = item;
        _dragStartPoint = e.GetPosition(AppsHost);
    }

    private void AppsHost_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        var current = e.GetPosition(AppsHost);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var item = _dragItem;
        _dragItem = null;

        try
        {
            DragDrop.DoDragDrop(
                AppsHost,
                new DataObject(AppDragFormat, item),
                DragDropEffects.Move);
        }
        finally
        {
            RemoveDropIndicator();
        }
    }

    private void AppsHost_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(AppDragFormat) || e.Data.GetData(AppDragFormat) is not AppItem)
            return;

        var collection = _workspace.SelectedCollection;
        if (collection is null)
            return;

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        ShowDropIndicator(FindInsertionIndex(e.GetPosition(AppsHost), collection));
    }

    private void AppsHost_DragLeave(object sender, DragEventArgs e)
    {
        var point = e.GetPosition(AppsHost);
        if (point.X >= 0 && point.Y >= 0 && point.X <= AppsHost.ActualWidth && point.Y <= AppsHost.ActualHeight)
            return;

        RemoveDropIndicator();
    }

    private void AppsHost_Drop(object sender, DragEventArgs e)
    {
        RemoveDropIndicator();

        if (!e.Data.GetDataPresent(AppDragFormat) || e.Data.GetData(AppDragFormat) is not AppItem item)
            return;

        var collection = _workspace.SelectedCollection;
        if (collection is null)
            return;

        e.Handled = true;

        var oldIndex = collection.Items.IndexOf(item);
        if (oldIndex < 0)
            return;

        var target = FindInsertionIndex(e.GetPosition(AppsHost), collection);
        if (target > collection.Items.Count)
            target = collection.Items.Count;

        // ObservableCollection.Move 的目标是“移除源项后的最终索引”。
        if (oldIndex < target)
            target--;

        target = Math.Clamp(target, 0, collection.Items.Count - 1);
        if (oldIndex == target)
            return;

        collection.Items.Move(oldIndex, target);
        collection.MarkDirty();
        UpdateSaveStatus();
        StatusText.Text = $"已调整“{collection.Name}”的图标顺序，待保存";
    }

    private int FindInsertionIndex(Point point, Collection collection)
    {
        var item = FindAppItem(VisualTreeHelper.HitTest(AppsHost, point)?.VisualHit as DependencyObject);
        if (item is null)
            return collection.Items.Count;

        var index = collection.Items.IndexOf(item);
        if (index < 0)
            return collection.Items.Count;

        if (AppsHost.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
            return index + 1;

        var bounds = container.TransformToAncestor(AppsHost)
            .TransformBounds(new Rect(new Point(0, 0), container.RenderSize));

        return point.X < bounds.Left + bounds.Width / 2 ? index : index + 1;
    }

    private void ShowDropIndicator(int index)
    {
        var layer = AdornerLayer.GetAdornerLayer(AppsHost);
        if (layer is null)
            return;

        if (_dropAdorner is null)
        {
            _dropAdorner = new InsertionAdorner(AppsHost);
            layer.Add(_dropAdorner);
        }

        var count = _workspace.SelectedCollection?.Items.Count ?? 0;
        if (count == 0)
        {
            _dropAdorner.Update(2, 4, 48);
            return;
        }

        var targetIndex = Math.Clamp(index, 0, count - 1);
        if (AppsHost.ItemContainerGenerator.ContainerFromIndex(targetIndex) is not FrameworkElement container)
        {
            _dropAdorner.Update(2, 4, 48);
            return;
        }

        var bounds = container.TransformToAncestor(AppsHost)
            .TransformBounds(new Rect(new Point(0, 0), container.RenderSize));

        var x = index >= count ? bounds.Right + 2 : bounds.Left - 2;
        _dropAdorner.Update(x, bounds.Top + 4, bounds.Height - 8);
    }

    private void RemoveDropIndicator()
    {
        if (_dropAdorner is null)
            return;

        var layer = AdornerLayer.GetAdornerLayer(AppsHost);
        layer?.Remove(_dropAdorner);
        _dropAdorner = null;
    }

    private AppItem? FindAppItem(DependencyObject? node)
    {
        while (node is not null && !ReferenceEquals(node, AppsHost))
        {
            if (node is FrameworkElement { DataContext: AppItem item })
                return item;

            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : null;
        }

        return null;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T typed)
                return typed;

            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : null;
        }

        return null;
    }

    private void DropZone_DragEnter(object sender, DragEventArgs e) => UpdateDragFeedback(e, true);

    private void DropZone_DragOver(object sender, DragEventArgs e) => UpdateDragFeedback(e, true);

    private void DropZone_DragLeave(object sender, DragEventArgs e) => UpdateDragFeedback(e, false);

    private void UpdateDragFeedback(DragEventArgs e, bool over)
    {
        var acceptable = over
                        && e.Data.GetDataPresent(DataFormats.FileDrop)
                        && _workspace.SelectedCollection is not null;

        e.Effects = acceptable ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        SetDropHighlight(acceptable);
    }

    private void SetDropHighlight(bool active)
    {
        DropZone.BorderBrush = LookupBrush(active ? "DropActiveBorder" : "CardBorder");
        DropZone.Background = LookupBrush(active ? "DropActiveBackground" : "CardBackground");
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        SetDropHighlight(false);

        var collection = _workspace.SelectedCollection;
        if (collection is null) return;

        var paths = ExtractSupportedPaths(e.Data);
        if (paths.Count == 0) return;

        await AddPathsAsync(collection, paths);
    }

    private static List<string> ExtractSupportedPaths(IDataObject data)
    {
        var result = new List<string>();
        if (!data.GetDataPresent(DataFormats.FileDrop)) return result;
        if (data.GetData(DataFormats.FileDrop) is not string[] dropped) return result;

        foreach (var path in dropped)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            var extension = Path.GetExtension(path);
            if (SupportedDropExtensions.Any(ext => ext.Equals(extension, StringComparison.OrdinalIgnoreCase)))
                result.Add(path);
        }

        return result;
    }

    /// <summary>
    /// 先把条目一次性加进 UI（立刻可见），再逐个后台补图标，
    /// 因此拖入 20~50 个快捷方式不会卡住 UI 线程。
    /// </summary>
    private async Task AddPathsAsync(Collection target, IReadOnlyList<string> paths)
    {
        var added = new List<AppItem>();

        foreach (var path in paths)
        {
            if (target.Items.Any(item => string.Equals(item.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
                continue;

            var item = new AppItem(path);
            target.Items.Add(item);
            added.Add(item);
        }

        RefreshEmptyHint();
        target.MarkDirty();
        UpdateSaveStatus();

        foreach (var item in added)
        {
            var info = await _shell.InspectAsync(item.SourcePath);
            item.TargetPath = info.TargetPath;
            item.Arguments = info.Arguments;
            item.LaunchKind = info.LaunchKind;
            item.AppUserModelId = info.AppUserModelId;
            item.Icon = info.Icon;
            item.RefreshAvailability();
        }
    }
}



