using System.ComponentModel;

namespace GlassDesk.Models;

/// <summary>全局主题模式；当前设置中心按系统主题渲染，保留该字段供后续切换。</summary>
public enum AppThemeMode
{
    FollowSystem,
    Light,
    Dark
}

/// <summary>
/// 真正跨分组共享的设置：开机启动、渲染性能、设置窗口自身位置、主题。
/// 不包含任何 Dock 外观、交互或位置参数，那些属于每个 Collection。
/// </summary>
public sealed class GlobalSettings : ObservableObject
{
    public const double MinAutoDowngradeSeconds = 0;
    public const double MaxAutoDowngradeSeconds = 120;
    public const double DefaultAutoDowngradeSeconds = 10;

    private bool _isAutoStartEnabled;
    private DockPerformanceMode _performanceMode = DockPerformanceMode.Normal;
    private double _autoDowngradeSeconds = DefaultAutoDowngradeSeconds;
    private bool _isHighRefreshAlways;
    private AppThemeMode _theme = AppThemeMode.FollowSystem;
    private bool _hasSettingsWindowPosition;
    private double _settingsWindowLeft;
    private double _settingsWindowTop;
    private double _settingsWindowWidth = 1120;
    private double _settingsWindowHeight = 740;

    // 运行时读取，不落盘；只用于设置中心提示。
    private int _displayRefreshRate;

    public bool IsAutoStartEnabled
    {
        get => _isAutoStartEnabled;
        set => SetProperty(ref _isAutoStartEnabled, value);
    }

    public DockPerformanceMode PerformanceMode
    {
        get => _performanceMode;
        set
        {
            if (SetProperty(ref _performanceMode, value))
                OnPropertyChanged(nameof(IsHighRefresh));
        }
    }

    public bool IsHighRefresh => _performanceMode == DockPerformanceMode.HighRefresh;

    public double AutoDowngradeSeconds
    {
        get => _autoDowngradeSeconds;
        set => SetProperty(ref _autoDowngradeSeconds,
            Math.Clamp(Math.Round(value, 0), MinAutoDowngradeSeconds, MaxAutoDowngradeSeconds));
    }

    public bool IsHighRefreshAlways
    {
        get => _isHighRefreshAlways;
        set => SetProperty(ref _isHighRefreshAlways, value);
    }

    public AppThemeMode Theme
    {
        get => _theme;
        set => SetProperty(ref _theme, value);
    }

    public bool HasSettingsWindowPosition
    {
        get => _hasSettingsWindowPosition;
        set => SetProperty(ref _hasSettingsWindowPosition, value);
    }

    public double SettingsWindowLeft
    {
        get => _settingsWindowLeft;
        set => SetProperty(ref _settingsWindowLeft, value);
    }

    public double SettingsWindowTop
    {
        get => _settingsWindowTop;
        set => SetProperty(ref _settingsWindowTop, value);
    }

    public double SettingsWindowWidth
    {
        get => _settingsWindowWidth;
        set => SetProperty(ref _settingsWindowWidth, Math.Max(960, value));
    }

    public double SettingsWindowHeight
    {
        get => _settingsWindowHeight;
        set => SetProperty(ref _settingsWindowHeight, Math.Max(620, value));
    }

    public int DisplayRefreshRate
    {
        get => _displayRefreshRate;
        set
        {
            if (!SetProperty(ref _displayRefreshRate, value)) return;
            OnPropertyChanged(nameof(RefreshRateNote));
            OnPropertyChanged(nameof(HighRefreshHint));
        }
    }

    public string RefreshRateNote => _displayRefreshRate > 0
        ? $"显示器刷新率：{_displayRefreshRate} Hz"
        : "未读到显示器刷新率";

    public string HighRefreshHint => _displayRefreshRate switch
    {
        <= 0 => "高性能模式已开启；暂时读不到显示器刷新率",
        var hz => $"高性能模式已开启；动画帧率上限跟随显示器，为 {hz} Hz"
    };

    public void ResetToDefault()
    {
        IsAutoStartEnabled = false;
        PerformanceMode = DockPerformanceMode.Normal;
        AutoDowngradeSeconds = DefaultAutoDowngradeSeconds;
        IsHighRefreshAlways = false;
        Theme = AppThemeMode.FollowSystem;
        HasSettingsWindowPosition = false;
    }

    public GlobalSettings Snapshot()
    {
        var copy = new GlobalSettings();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(GlobalSettings source)
    {
        IsAutoStartEnabled = source.IsAutoStartEnabled;
        PerformanceMode = source.PerformanceMode;
        AutoDowngradeSeconds = source.AutoDowngradeSeconds;
        IsHighRefreshAlways = source.IsHighRefreshAlways;
        Theme = source.Theme;
        HasSettingsWindowPosition = source.HasSettingsWindowPosition;
        SettingsWindowLeft = source.SettingsWindowLeft;
        SettingsWindowTop = source.SettingsWindowTop;
        SettingsWindowWidth = source.SettingsWindowWidth;
        SettingsWindowHeight = source.SettingsWindowHeight;
    }
}
