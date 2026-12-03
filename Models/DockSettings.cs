using System.ComponentModel;

namespace GlassDesk.Models;

/// <summary>托盘色调。</summary>
public enum DockTrayTone
{
    FollowSystem,
    Dark,
    Light
}

/// <summary>反光样式：A 图标倒影（默认） / B 主色光斑 / 关闭。</summary>
public enum DockReflectionStyle
{
    IconReflection,
    GlowSpot,
    None
}

/// <summary>Dock 层级模式：阶段 5 只持久化，桌面层是唯一实际启用的模式。</summary>
public enum DockZMode
{
    /// <summary>贴桌面图标层之上、所有普通窗口之下。</summary>
    DesktopLayer,

    /// <summary>常驻最前（枚举保留，面板不提供开关）。</summary>
    Topmost
}

/// <summary>悬停放大回弹强度：映射弹簧阻尼（高回弹 = 小阻尼）。</summary>
public enum DockBounceStrength
{
    Low,
    Medium,
    High
}

/// <summary>玻璃色调预设（FollowTheme 按系统深浅色取深灰/浅灰）。</summary>
public enum DockGlassTint
{
    FollowTheme,
    Ink,          // #1A1A1A 墨黑
    Graphite,     // #22262E 石墨
    LightGray,    // #F0F0F0 浅灰
    ColdWhite,    // #FAFBFF 冷白
    NightBlue     // #16233A 夜蓝
}

/// <summary>流动高光速度。</summary>
public enum DockFlowSpeed
{
    Slow,
    Medium,
    Fast
}

/// <summary>
/// 渲染性能模式（阶段 8）。
/// 注意：WPF 渲染跟随显示器合成时钟，60Hz 屏幕上不可能超过 60fps。
/// HighRefresh 真实作用是解除为省电加的节流（空闲停渲染 / 静止降采样），不是突破硬件刷新率。
/// </summary>
public enum DockPerformanceMode
{
    /// <summary>省电（默认）：鼠标静止 200ms 后恢复高质量位图，弹簧收敛即停掉 CompositionTarget.Rendering。</summary>
    Normal,

    /// <summary>高性能：渲染常驻（仅失焦 / 不可见 / 拖动时暂停），全程高质量位图，弹簧跟随实际 dt。</summary>
    HighRefresh
}

/// <summary>
/// Dock 形态参数。阶段 5 起全部字段都会写进 %AppData%\GlassDesk\settings.json。
/// 任何一次 PropertyChanged 都会让 DockWindow 实时重排，同时由持久化服务做防抖落盘。
/// </summary>
public sealed class DockSettings : ObservableObject
{
    public const int MinIconSize = 48;
    public const int MaxIconSize = 64;
    public const int MinIconCount = 1;
    public const int MaxIconCount = 24;
    public const int MinSpacing = 0;
    public const int MaxSpacing = 24;
    public const int MinTrayHeight = 72;
    public const int MaxTrayHeight = 96;
    public const int MinTrayCorner = 0;
    public const int MaxTrayCorner = 40;
    public const double MinMaxScale = 1.6;
    public const double MaxMaxScale = 2.0;
    public const double MinInfluenceRadius = 120;
    public const double MaxInfluenceRadius = 200;
    public const double MinReflectionIntensity = 0.2;
    public const double MaxReflectionIntensity = 1.0;
    public const double MinTintOpacity = 0.0;
    public const double MaxTintOpacity = 0.9;
    public const double MinIconCornerRadius = 0;
    public const double MaxIconCornerRadius = 24;

    // —— 阶段 8：点击弹跳 ——
    public const double MinJumpHeight = 0;
    public const double MaxJumpHeight = 60;
    public const double DefaultJumpHeight = 28;

    // —— 阶段 7：玻璃外观 ——
    public const double MinGlassNoise = 0.0;
    public const double MaxGlassNoise = 0.15;
    public const double MinEdgeHighlight = 0.0;
    public const double MaxEdgeHighlight = 0.3;
    public const double MinInnerShadow = 0.0;
    public const double MaxInnerShadow = 0.4;
    public const double MinOuterShadowBlur = 0.0;
    public const double MaxOuterShadowBlur = 24.0;
    public const double MinOuterShadowOpacity = 0.0;
    public const double MaxOuterShadowOpacity = 0.5;
    // —— 高性能模式目标帧率（全局设置引用） ——
    public const int HighRefreshTargetFps = 120;

    /// <summary>托盘左右内边距：图标区之外的水平留白。</summary>
    public const int TrayHorizontalPadding = 12;

    private int _iconBaseSize = 56;
    private int _iconCount = 8;
    private int _spacing = 10;
    private int _trayHeight = 84;
    private int _trayCorner = 24;
    private double _maxScale = 1.8;
    private double _influenceRadius = 160;
    private double _reflectionIntensity = 0.6;
    private double _iconCornerRadius = 12;
    private double _jumpHeight = DefaultJumpHeight;
    private DockBounceStrength _bounceStrength = DockBounceStrength.Medium;
    private double _trayTintOpacity = 0.35;
    private DockGlassTint _glassTint = DockGlassTint.FollowTheme;
    private double _glassNoise = 0.05;
    private double _edgeHighlight = 0.12;
    private double _innerShadow = 0.15;
    private bool _isOuterShadowEnabled;
    private double _outerShadowBlur = 12;
    private double _outerShadowOpacity = 0.25;
    private bool _isFlowHighlightEnabled;
    private DockFlowSpeed _flowSpeed = DockFlowSpeed.Medium;
    private bool _isPositionLocked;
    private bool _isMagnifyEnabled = true;
    private bool _isReflectionEnabled = true;
    private bool _isEntryEffectEnabled = true;

    private DockTrayTone _trayTone = DockTrayTone.FollowSystem;
    private DockReflectionStyle _reflectionStyle = DockReflectionStyle.IconReflection;
    private DockZMode _zMode = DockZMode.DesktopLayer;

    private int _lastScreenX = int.MinValue;
    private int _lastScreenY = int.MinValue;
    private string? _lastMonitorDevice;
    private double _lastDpi = 1.0;

    /// <summary>
    /// 只恢复外观与交互参数：应用列表、Dock 位置、开机启动保持不变。
    /// </summary>
    public void ResetToDefault()
    {
        IconBaseSize = 56;
        IconCount = 8;
        Spacing = 10;

        TrayHeight = 84;
        TrayCorner = 24;
        IconCornerRadius = 12;

        MaxScale = 1.8;
        InfluenceRadius = 160;
        BounceStrength = DockBounceStrength.Medium;
        JumpHeight = DefaultJumpHeight;

        IsMagnifyEnabled = true;
        IsReflectionEnabled = true;
        ReflectionStyle = DockReflectionStyle.IconReflection;
        ReflectionIntensity = 0.6;
        IsEntryEffectEnabled = true;

        GlassTint = DockGlassTint.FollowTheme;
        TrayTintOpacity = 0.35;
        GlassNoise = 0.05;
        EdgeHighlight = 0.12;
        InnerShadow = 0.15;
        IsOuterShadowEnabled = false;
        OuterShadowBlur = 12;
        OuterShadowOpacity = 0.25;
        IsFlowHighlightEnabled = false;
        FlowSpeed = DockFlowSpeed.Medium;

        TrayTone = DockTrayTone.FollowSystem;
        IsPositionLocked = false;
        ZMode = DockZMode.DesktopLayer;
    }

    /// <summary>位置被记录（拖动结束 / 重置 / 启动恢复）时触发，供持久化服务落盘。</summary>
    public event Action? PlacementChanged;

    public int IconBaseSize
    {
        get => _iconBaseSize;
        set
        {
            if (SetProperty(ref _iconBaseSize, Math.Clamp(value, MinIconSize, MaxIconSize)))
                OnPropertyChanged(nameof(TrayLength));
        }
    }

    public int IconCount
    {
        get => _iconCount;
        set
        {
            if (SetProperty(ref _iconCount, Math.Clamp(value, MinIconCount, MaxIconCount)))
                OnPropertyChanged(nameof(TrayLength));
        }
    }

    public int Spacing
    {
        get => _spacing;
        set
        {
            if (SetProperty(ref _spacing, Math.Clamp(value, MinSpacing, MaxSpacing)))
                OnPropertyChanged(nameof(TrayLength));
        }
    }

    public int TrayHeight
    {
        get => _trayHeight;
        set
        {
            if (!SetProperty(ref _trayHeight, Math.Clamp(value, MinTrayHeight, MaxTrayHeight)))
                return;

            // 圆角不得超过托盘高度的一半，否则 Border 会报无效值
            if (_trayCorner > _trayHeight / 2)
                TrayCorner = _trayHeight / 2;
        }
    }

    public int TrayCorner
    {
        get => _trayCorner;
        set => SetProperty(ref _trayCorner, Math.Clamp(value, MinTrayCorner, Math.Min(MaxTrayCorner, TrayHeight / 2)));
    }

    public double MaxScale
    {
        get => _maxScale;
        set => SetProperty(ref _maxScale, Math.Clamp(Math.Round(value, 2), MinMaxScale, MaxMaxScale));
    }

    public double InfluenceRadius
    {
        get => _influenceRadius;
        set => SetProperty(ref _influenceRadius, Math.Clamp(value, MinInfluenceRadius, MaxInfluenceRadius));
    }

    /// <summary>反光强度：映射倒影起始 alpha / 光斑中心 alpha。</summary>
    public double ReflectionIntensity
    {
        get => _reflectionIntensity;
        set => SetProperty(ref _reflectionIntensity, Math.Clamp(Math.Round(value, 2), MinReflectionIntensity, MaxReflectionIntensity));
    }

    /// <summary>托盘色调层不透明度，0.0–0.9。</summary>
    public double TrayTintOpacity
    {
        get => _trayTintOpacity;
        set => SetProperty(ref _trayTintOpacity, Math.Clamp(Math.Round(value, 2), MinTintOpacity, MaxTintOpacity));
    }

    // —— 玻璃外观参数（全部实时生效 + 持久化） ——

    public DockGlassTint GlassTint
    {
        get => _glassTint;
        set => SetProperty(ref _glassTint, value);
    }

    /// <summary>噪点强度 0–0.15。</summary>
    public double GlassNoise
    {
        get => _glassNoise;
        set => SetProperty(ref _glassNoise, Math.Clamp(Math.Round(value, 3), MinGlassNoise, MaxGlassNoise));
    }

    /// <summary>顶部 1px 边缘高光强度 0–0.3。</summary>
    public double EdgeHighlight
    {
        get => _edgeHighlight;
        set => SetProperty(ref _edgeHighlight, Math.Clamp(Math.Round(value, 3), MinEdgeHighlight, MaxEdgeHighlight));
    }

    /// <summary>内阴影（内边缘暗角）强度 0–0.4。</summary>
    public double InnerShadow
    {
        get => _innerShadow;
        set => SetProperty(ref _innerShadow, Math.Clamp(Math.Round(value, 3), MinInnerShadow, MaxInnerShadow));
    }

    public bool IsOuterShadowEnabled
    {
        get => _isOuterShadowEnabled;
        set => SetProperty(ref _isOuterShadowEnabled, value);
    }

    /// <summary>外阴影模糊半径 0–24。</summary>
    public double OuterShadowBlur
    {
        get => _outerShadowBlur;
        set => SetProperty(ref _outerShadowBlur, Math.Clamp(Math.Round(value, 1), MinOuterShadowBlur, MaxOuterShadowBlur));
    }

    /// <summary>外阴影不透明度 0–0.5。</summary>
    public double OuterShadowOpacity
    {
        get => _outerShadowOpacity;
        set => SetProperty(ref _outerShadowOpacity, Math.Clamp(Math.Round(value, 3), MinOuterShadowOpacity, MaxOuterShadowOpacity));
    }

    public bool IsFlowHighlightEnabled
    {
        get => _isFlowHighlightEnabled;
        set => SetProperty(ref _isFlowHighlightEnabled, value);
    }

    public DockFlowSpeed FlowSpeed
    {
        get => _flowSpeed;
        set => SetProperty(ref _flowSpeed, value);
    }


    /// <summary>流动高光往返一次的时长（秒）。</summary>
    public double FlowPeriodSeconds => _flowSpeed switch
    {
        DockFlowSpeed.Slow => 9.0,
        DockFlowSpeed.Fast => 3.5,
        _ => 6.0
    };

    /// <summary>图标圆角半径（DIP），0–24，默认 12。放大时随 ScaleTransform 同比放大。</summary>
    public double IconCornerRadius
    {
        get => _iconCornerRadius;
        set => SetProperty(ref _iconCornerRadius, Math.Clamp(Math.Round(value, 1), MinIconCornerRadius, MaxIconCornerRadius));
    }

    /// <summary>
    /// 点击弹跳高度（DIP），0–60，默认 28。0 = 关闭弹跳。
    /// 阶段 8 只存内存（DockSettings 实例），不进 settings.json；重启回到默认 28。
    /// 每次点击时由 DockWindow 现读，滑块改动立即影响下一次点击。
    /// </summary>
    public double JumpHeight
    {
        get => _jumpHeight;
        set => SetProperty(ref _jumpHeight, Math.Clamp(Math.Round(value, 0), MinJumpHeight, MaxJumpHeight));
    }

    /// <summary>悬停放大回弹强度：低 / 中 / 高 → 弹簧 damping 30 / 22 / 16。</summary>
    public DockBounceStrength BounceStrength
    {
        get => _bounceStrength;
        set => SetProperty(ref _bounceStrength, value);
    }

    /// <summary>回弹强度对应的弹簧阻尼系数（mass = 1）。</summary>
    public double BounceDamping => _bounceStrength switch
    {
        DockBounceStrength.Low => 30.0,
        DockBounceStrength.High => 16.0,
        _ => 22.0
    };

    public bool IsPositionLocked
    {
        get => _isPositionLocked;
        set => SetProperty(ref _isPositionLocked, value);
    }

    /// <summary>悬停放大总开关（关掉后鼠标扫过不再放大）。</summary>
    public bool IsMagnifyEnabled
    {
        get => _isMagnifyEnabled;
        set => SetProperty(ref _isMagnifyEnabled, value);
    }

    /// <summary>反光总开关（与 ReflectionStyle=None 等效，两者任一关闭即不画反光）。</summary>
    public bool IsReflectionEnabled
    {
        get => _isReflectionEnabled;
        set => SetProperty(ref _isReflectionEnabled, value);
    }

    /// <summary>入场特效开关（Dock 首次出现时的一次性淡入）。</summary>
    public bool IsEntryEffectEnabled
    {
        get => _isEntryEffectEnabled;
        set => SetProperty(ref _isEntryEffectEnabled, value);
    }

    public DockTrayTone TrayTone
    {
        get => _trayTone;
        set => SetProperty(ref _trayTone, value);
    }

    public DockReflectionStyle ReflectionStyle
    {
        get => _reflectionStyle;
        set => SetProperty(ref _reflectionStyle, value);
    }

    public DockZMode ZMode
    {
        get => _zMode;
        set => SetProperty(ref _zMode, value);
    }

    /// <summary>图标数量驱动的托盘长度（只读派生值）。</summary>
    public int TrayLength =>
        IconCount * IconBaseSize + Math.Max(0, IconCount - 1) * Spacing + TrayHorizontalPadding * 2;

    // —— 位置记忆 ——
    public int LastScreenX => _lastScreenX;
    public int LastScreenY => _lastScreenY;
    public string? LastMonitorDevice => _lastMonitorDevice;

    /// <summary>保存位置时的 DIP 比例，用来在 DPI 变化后按比例修正坐标。</summary>
    public double LastDpi => _lastDpi;

    public bool HasStoredPosition => _lastScreenX != int.MinValue && _lastScreenY != int.MinValue;

    public void StorePosition(int screenX, int screenY, string? monitorDevice, double dpi = 1.0)
    {
        _lastScreenX = screenX;
        _lastScreenY = screenY;
        _lastMonitorDevice = monitorDevice;
        _lastDpi = dpi > 0 ? dpi : 1.0;
        OnPropertyChanged(nameof(HasStoredPosition));
        OnPropertyChanged(nameof(LastScreenX));
        OnPropertyChanged(nameof(LastScreenY));
        OnPropertyChanged(nameof(LastMonitorDevice));
        OnPropertyChanged(nameof(LastDpi));
        PlacementChanged?.Invoke();
    }

    /// <summary>启动时从配置文件恢复位置（不触发落盘，避免回写原文件）。</summary>
    public void RestorePosition(int screenX, int screenY, string? monitorDevice, double dpi)
    {
        _lastScreenX = screenX;
        _lastScreenY = screenY;
        _lastMonitorDevice = monitorDevice;
        _lastDpi = dpi > 0 ? dpi : 1.0;
    }

    /// <summary>复制一份不带事件订阅的独立快照，用于「丢弃未保存修改」。</summary>
    public DockSettings Snapshot()
    {
        var copy = new DockSettings();
        copy.CopyFrom(this);
        return copy;
    }

    /// <summary>
    /// 从一个快照恢复所有分组级字段。位置也恢复；未保存过位置的快照会清空位置。
    /// 调用方负责在恢复期间抑制 dirty 标记。
    /// </summary>
    public void CopyFrom(DockSettings source)
    {
        IconBaseSize = source.IconBaseSize;
        IconCount = source.IconCount;
        Spacing = source.Spacing;
        TrayHeight = source.TrayHeight;
        TrayCorner = source.TrayCorner;
        IconCornerRadius = source.IconCornerRadius;

        MaxScale = source.MaxScale;
        InfluenceRadius = source.InfluenceRadius;
        IsMagnifyEnabled = source.IsMagnifyEnabled;
        BounceStrength = source.BounceStrength;
        JumpHeight = source.JumpHeight;

        IsReflectionEnabled = source.IsReflectionEnabled;
        ReflectionStyle = source.ReflectionStyle;
        ReflectionIntensity = source.ReflectionIntensity;
        IsEntryEffectEnabled = source.IsEntryEffectEnabled;

        GlassTint = source.GlassTint;
        TrayTintOpacity = source.TrayTintOpacity;
        GlassNoise = source.GlassNoise;
        EdgeHighlight = source.EdgeHighlight;
        InnerShadow = source.InnerShadow;
        IsOuterShadowEnabled = source.IsOuterShadowEnabled;
        OuterShadowBlur = source.OuterShadowBlur;
        OuterShadowOpacity = source.OuterShadowOpacity;
        IsFlowHighlightEnabled = source.IsFlowHighlightEnabled;
        FlowSpeed = source.FlowSpeed;

        TrayTone = source.TrayTone;
        IsPositionLocked = source.IsPositionLocked;
        ZMode = source.ZMode;

        if (source.HasStoredPosition)
            RestorePosition(source.LastScreenX, source.LastScreenY, source.LastMonitorDevice, source.LastDpi);
        else
            ClearStoredPosition();
    }

    /// <summary>清空位置记忆，不触发 PlacementChanged，避免恢复快照时误标记 dirty。</summary>
    public void ClearStoredPosition()
    {
        _lastScreenX = int.MinValue;
        _lastScreenY = int.MinValue;
        _lastMonitorDevice = null;
        _lastDpi = 1.0;
    }
}
