using GlassDesk.Models;

namespace GlassDesk.Services;

/// <summary>
/// 把 settings.json 里的分组设置/全局设置应用到运行期对象。
/// 位置只写入内存（RestorePosition），落盘由保存按钮/退出兜底触发。
/// </summary>
internal static class SettingsApplier
{
    public static void Apply(CollectionDockState state, DockSettings settings)
    {
        settings.IconBaseSize = state.IconBaseSize;
        settings.IconCount = state.IconCount;
        settings.Spacing = state.Spacing;
        settings.TrayHeight = state.TrayHeight;
        settings.TrayCorner = state.TrayCorner;

        settings.MaxScale = state.MaxScale;
        settings.InfluenceRadius = state.InfluenceRadius;
        settings.JumpHeight = state.JumpHeight;
        settings.IsMagnifyEnabled = state.MagnifyEnabled;

        settings.TrayTone = ParseEnum(state.TrayTone, DockTrayTone.FollowSystem);
        settings.TrayTintOpacity = state.TrayTintOpacity;

        settings.IsReflectionEnabled = state.ReflectionEnabled;
        settings.ReflectionIntensity = state.ReflectionIntensity;
        settings.ReflectionStyle = ParseEnum(state.ReflectionStyle, DockReflectionStyle.IconReflection);

        settings.IconCornerRadius = state.IconCornerRadius;
        settings.BounceStrength = ParseEnum(state.BounceStrength, DockBounceStrength.Medium);

        settings.GlassTint = ParseEnum(state.GlassTint, DockGlassTint.FollowTheme);
        settings.GlassNoise = state.GlassNoise;
        settings.EdgeHighlight = state.EdgeHighlight;
        settings.InnerShadow = state.InnerShadow;
        settings.IsOuterShadowEnabled = state.OuterShadowEnabled;
        settings.OuterShadowBlur = state.OuterShadowBlur;
        settings.OuterShadowOpacity = state.OuterShadowOpacity;
        settings.IsFlowHighlightEnabled = state.FlowHighlightEnabled;
        settings.FlowSpeed = ParseEnum(state.FlowSpeed, DockFlowSpeed.Medium);

        settings.IsEntryEffectEnabled = state.EntryEffectEnabled;
        settings.IsPositionLocked = state.DockLocked;
        settings.ZMode = ParseEnum(state.DockZMode, DockZMode.DesktopLayer);

        if (state.HasPosition)
            settings.RestorePosition(state.DockScreenX, state.DockScreenY, state.DockMonitorDeviceName, state.DockDpi);
    }

    public static void ApplyGlobal(GlobalState state, GlobalSettings settings)
    {
        settings.IsAutoStartEnabled = state.AutoStart;
        settings.PerformanceMode = ParseEnum(state.PerformanceMode, DockPerformanceMode.Normal);
        settings.AutoDowngradeSeconds = state.AutoDowngradeSeconds;
        settings.IsHighRefreshAlways = state.HighRefreshAlways;
        settings.Theme = ParseEnum(state.Theme, AppThemeMode.FollowSystem);
        settings.HasSettingsWindowPosition = state.HasSettingsWindowPosition;
        settings.SettingsWindowLeft = state.SettingsWindowLeft;
        settings.SettingsWindowTop = state.SettingsWindowTop;
        settings.SettingsWindowWidth = state.SettingsWindowWidth;
        settings.SettingsWindowHeight = state.SettingsWindowHeight;
    }

    /// <summary>旧 schema：性能/开机启动在 Dock 顶块里，迁移时写入 Global。</summary>
    public static void ApplyLegacyGlobal(DockState state, GlobalSettings settings)
    {
        settings.IsAutoStartEnabled = state.AutoStart;
        settings.PerformanceMode = ParseEnum(state.PerformanceMode, DockPerformanceMode.Normal);
        settings.AutoDowngradeSeconds = state.AutoDowngradeSeconds;
        settings.IsHighRefreshAlways = state.HighRefreshAlways;
    }

    private static T ParseEnum<T>(string? raw, T fallback) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        return Enum.TryParse<T>(raw, ignoreCase: true, out var value) && Enum.IsDefined(typeof(T), value)
            ? value
            : fallback;
    }
}
