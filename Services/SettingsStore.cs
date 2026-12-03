using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlassDesk.Models;

namespace GlassDesk.Services;

/// <summary>
/// settings.json 的新结构（schema 7）：
/// { ActiveCollectionId, Collections: [ { Id, Name, Tab..., Settings, Apps } ], Global }
/// 旧结构在加载时识别并迁移，迁移前会先复制一份旧文件。
/// </summary>
public sealed class AppSettingsDocument
{
    public string SchemaVersion { get; set; } = "7";

    public string? ActiveCollectionId { get; set; }

    public List<CollectionState> Collections { get; set; } = new();

    public GlobalState Global { get; set; } = new();

    /// <summary>加载期标记：当前文档来自旧结构，需要迁移。</summary>
    [JsonIgnore]
    public bool IsLegacy { get; set; }

    // —— 旧结构字段，仅用于反序列化迁移；新结构写入时为 null，不落盘 ——
    public DockState? Dock { get; set; }

    public WorkspaceState? Workspace { get; set; }
}

/// <summary>每个分组独立的 Dock 设置（不含开机启动/性能等全局项）。</summary>
public class CollectionDockState
{
    // —— 位置 ——
    public bool HasPosition { get; set; }
    public int DockScreenX { get; set; }
    public int DockScreenY { get; set; }
    public string? DockMonitorDeviceName { get; set; }
    public double DockDpi { get; set; } = 1.0;
    public bool DockLocked { get; set; }
    public string DockZMode { get; set; } = nameof(Models.DockZMode.DesktopLayer);

    // —— 形态 ——
    public int IconBaseSize { get; set; } = 56;
    public int IconCount { get; set; } = 8;
    public int Spacing { get; set; } = 10;
    public int TrayHeight { get; set; } = 84;
    public int TrayCorner { get; set; } = 24;
    public int TrayLength { get; set; }

    // —— 放大 ——
    public double MaxScale { get; set; } = 1.8;
    public double InfluenceRadius { get; set; } = 160;
    public bool MagnifyEnabled { get; set; } = true;

    // —— 交互：点击弹跳 ——
    public double JumpHeight { get; set; } = DockSettings.DefaultJumpHeight;

    // —— 反光 / 色调 ——
    public string TrayTone { get; set; } = nameof(DockTrayTone.FollowSystem);
    public double TrayTintOpacity { get; set; } = 0.61;
    public bool ReflectionEnabled { get; set; } = true;
    public double ReflectionIntensity { get; set; } = 0.6;
    public string ReflectionStyle { get; set; } = nameof(Models.DockReflectionStyle.IconReflection);
    public double IconCornerRadius { get; set; } = 12;
    public string BounceStrength { get; set; } = nameof(Models.DockBounceStrength.Medium);

    // —— 玻璃外观 ——
    public string GlassTint { get; set; } = nameof(Models.DockGlassTint.FollowTheme);
    public double GlassNoise { get; set; } = 0.05;
    public double EdgeHighlight { get; set; } = 0.12;
    public double InnerShadow { get; set; } = 0.15;
    public bool OuterShadowEnabled { get; set; }
    public double OuterShadowBlur { get; set; } = 12;
    public double OuterShadowOpacity { get; set; } = 0.25;
    public bool FlowHighlightEnabled { get; set; }
    public string FlowSpeed { get; set; } = nameof(Models.DockFlowSpeed.Medium);

    // —— 特效 ——
    public bool EntryEffectEnabled { get; set; } = true;
}

/// <summary>旧 schema 的 Dock 顶块；迁移后性能/开机启动进 Global，其余复制给第一个分组。</summary>
public sealed class DockState : CollectionDockState
{
    public bool AutoStart { get; set; }
    public string PerformanceMode { get; set; } = nameof(Models.DockPerformanceMode.Normal);
    public double AutoDowngradeSeconds { get; set; } = GlobalSettings.DefaultAutoDowngradeSeconds;
    public bool HighRefreshAlways { get; set; }
}

/// <summary>真正全局的设置。</summary>
public sealed class GlobalState
{
    public bool AutoStart { get; set; }
    public string PerformanceMode { get; set; } = nameof(Models.DockPerformanceMode.Normal);
    public double AutoDowngradeSeconds { get; set; } = GlobalSettings.DefaultAutoDowngradeSeconds;
    public bool HighRefreshAlways { get; set; }
    public string Theme { get; set; } = nameof(AppThemeMode.FollowSystem);
    public bool HasSettingsWindowPosition { get; set; }
    public double SettingsWindowLeft { get; set; }
    public double SettingsWindowTop { get; set; }
    public double SettingsWindowWidth { get; set; } = 1120;
    public double SettingsWindowHeight { get; set; } = 740;
}

public sealed class WorkspaceState
{
    public int SelectedGroupIndex { get; set; }
    public List<GroupState> Groups { get; set; } = new();
}

public sealed class GroupState
{
    public string Name { get; set; } = "标签页 1";
    public int SelectedCollectionIndex { get; set; }
    public List<CollectionState> Collections { get; set; } = new();
}

public sealed class CollectionState
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "默认分组";

    // 新 schema：每个 Collection 扁平存放在顶层 Collections，用 Tab* 还原标签页。
    public string TabId { get; set; } = "";
    public string TabName { get; set; } = "标签页 1";
    public int TabOrder { get; set; }
    public int CollectionOrder { get; set; }

    public CollectionDockState Settings { get; set; } = new();
    public List<ItemState> Apps { get; set; } = new();

    // 旧 schema 的字段名，仅用于迁移读取；新结构写入时为 null。
    public List<ItemState>? Items { get; set; }
}

public sealed class ItemState
{
    public string DisplayName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string? TargetPath { get; set; }
    public string? Arguments { get; set; }
    public string? LaunchKind { get; set; }
    public string? AppUserModelId { get; set; }
    public bool IsSystemDefault { get; set; }
}

/// <summary>
/// 配置读写：json 落盘在 %AppData%\GlassDesk\，写入走“临时文件 → 原子替换”。
/// 旧 schema 首次读取会备份旧文件；读取/迁移失败一律回退默认值，不崩溃。
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    public SettingsStore()
    {
        Directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GlassDesk");

        FilePath = Path.Combine(Directory, "settings.json");
    }

    public string Directory { get; }

    public string FilePath { get; }

    public bool LastLoadFailed { get; private set; }

    public string? LastBackupPath { get; private set; }

    /// <summary>旧结构迁移前备份的路径；无迁移时为 null。</summary>
    public string? LastMigrationBackupPath { get; private set; }

    public AppSettingsDocument? Load()
    {
        LastLoadFailed = false;
        LastBackupPath = null;
        LastMigrationBackupPath = null;

        if (!File.Exists(FilePath))
            return null;

        try
        {
            var json = File.ReadAllText(FilePath, Encoding.UTF8);
            var document = JsonSerializer.Deserialize<AppSettingsDocument>(json, JsonOptions);

            if (document is null)
                throw new JsonException("反序列化结果为空");

            document.IsLegacy = IsLegacyDocument(document);
            if (document.IsLegacy)
                LastMigrationBackupPath = TryBackup("settings.premigrate");

            return Sanitize(document);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or ArgumentException)
        {
            LastLoadFailed = true;
            LastBackupPath = TryBackupBrokenFile();
            AppLog.Warn($"settings.json 读取失败：{ex.Message}；已回退默认值" +
                        (LastBackupPath is null ? "（备份失败）" : $"（备份到 {LastBackupPath}）"));
            return null;
        }
    }

    /// <summary>原子写入：同目录临时文件 → File.Replace（目标不存在时 Move）。</summary>
    public void Save(AppSettingsDocument document)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            var json = JsonSerializer.Serialize(document, JsonOptions);
            var tempPath = FilePath + ".tmp";
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));

            if (File.Exists(FilePath))
            {
                try
                {
                    File.Replace(tempPath, FilePath, FilePath + ".bak", ignoreMetadataErrors: true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"File.Replace 失败（{ex.Message}），改用覆盖写入");
                }
            }

            if (File.Exists(FilePath))
                File.Delete(FilePath);

            File.Move(tempPath, FilePath);
        }
        catch (Exception ex)
        {
            AppLog.Error("配置写入失败", ex);
        }
    }

    private static bool IsLegacyDocument(AppSettingsDocument document)
    {
        if (!string.Equals(document.SchemaVersion, "7", StringComparison.Ordinal))
            return true;

        // 旧文件即使被手工改成 7，只要还有旧 Dock 且没有新的 Collections，也按旧结构处理。
        return document.Collections is null or { Count: 0 } && document.Dock is not null;
    }

    private static AppSettingsDocument Sanitize(AppSettingsDocument document)
    {
        document.Collections ??= new List<CollectionState>();
        document.Global ??= new GlobalState();

        SanitizeGlobal(document.Global);

        if (document.Dock is not null)
            SanitizeDock(document.Dock);

        foreach (var collection in document.Collections)
        {
            collection.Id ??= "";
            collection.Name ??= "分组";
            collection.TabId ??= "";
            collection.TabName ??= "标签页 1";
            collection.Settings ??= new CollectionDockState();
            SanitizeDock(collection.Settings);

            collection.Apps ??= new List<ItemState>();
            if (collection.Apps.Count == 0 && collection.Items is { Count: > 0 })
                collection.Apps = collection.Items;

            foreach (var item in collection.Apps)
                SanitizeItem(item);

            if (collection.Items is not null)
            {
                foreach (var item in collection.Items)
                    SanitizeItem(item);
            }
        }

        if (document.Workspace is null)
            document.Workspace = new WorkspaceState();

        document.Workspace.Groups ??= new List<GroupState>();
        foreach (var group in document.Workspace.Groups)
        {
            group.Name ??= "标签页";
            group.Collections ??= new List<CollectionState>();

            foreach (var collection in group.Collections)
            {
                collection.Name ??= "分组";
                collection.Items ??= new List<ItemState>();

                foreach (var item in collection.Items)
                    SanitizeItem(item);
            }
        }

        return document;
    }

    private static void SanitizeGlobal(GlobalState global)
    {
        if (!Enum.TryParse(global.PerformanceMode, out Models.DockPerformanceMode _))
            global.PerformanceMode = nameof(Models.DockPerformanceMode.Normal);

        global.AutoDowngradeSeconds = Math.Clamp(
            global.AutoDowngradeSeconds,
            GlobalSettings.MinAutoDowngradeSeconds,
            GlobalSettings.MaxAutoDowngradeSeconds);

        if (!Enum.TryParse(global.Theme, out AppThemeMode _))
            global.Theme = nameof(AppThemeMode.FollowSystem);

        if (global.SettingsWindowWidth < 960 || global.SettingsWindowWidth > 4000)
            global.SettingsWindowWidth = 1120;
        if (global.SettingsWindowHeight < 620 || global.SettingsWindowHeight > 3000)
            global.SettingsWindowHeight = 740;
    }

    private static void SanitizeDock(CollectionDockState dock)
    {
        dock.IconBaseSize = Math.Clamp(dock.IconBaseSize, DockSettings.MinIconSize, DockSettings.MaxIconSize);
        dock.IconCount = Math.Clamp(dock.IconCount, DockSettings.MinIconCount, DockSettings.MaxIconCount);
        dock.Spacing = Math.Clamp(dock.Spacing, DockSettings.MinSpacing, DockSettings.MaxSpacing);
        dock.TrayHeight = Math.Clamp(dock.TrayHeight, DockSettings.MinTrayHeight, DockSettings.MaxTrayHeight);
        dock.TrayCorner = Math.Clamp(dock.TrayCorner, DockSettings.MinTrayCorner, Math.Min(DockSettings.MaxTrayCorner, dock.TrayHeight / 2));
        dock.MaxScale = Math.Clamp(dock.MaxScale, DockSettings.MinMaxScale, DockSettings.MaxMaxScale);
        dock.InfluenceRadius = Math.Clamp(dock.InfluenceRadius, DockSettings.MinInfluenceRadius, DockSettings.MaxInfluenceRadius);
        dock.JumpHeight = Math.Clamp(dock.JumpHeight, DockSettings.MinJumpHeight, DockSettings.MaxJumpHeight);
        dock.ReflectionIntensity = Math.Clamp(dock.ReflectionIntensity, DockSettings.MinReflectionIntensity, DockSettings.MaxReflectionIntensity);
        dock.TrayTintOpacity = Math.Clamp(dock.TrayTintOpacity, DockSettings.MinTintOpacity, DockSettings.MaxTintOpacity);
        dock.IconCornerRadius = Math.Clamp(dock.IconCornerRadius, DockSettings.MinIconCornerRadius, DockSettings.MaxIconCornerRadius);

        if (!Enum.TryParse(dock.BounceStrength, out Models.DockBounceStrength _))
            dock.BounceStrength = nameof(Models.DockBounceStrength.Medium);

        dock.GlassNoise = Math.Clamp(dock.GlassNoise, DockSettings.MinGlassNoise, DockSettings.MaxGlassNoise);
        dock.EdgeHighlight = Math.Clamp(dock.EdgeHighlight, DockSettings.MinEdgeHighlight, DockSettings.MaxEdgeHighlight);
        dock.InnerShadow = Math.Clamp(dock.InnerShadow, DockSettings.MinInnerShadow, DockSettings.MaxInnerShadow);
        dock.OuterShadowBlur = Math.Clamp(dock.OuterShadowBlur, DockSettings.MinOuterShadowBlur, DockSettings.MaxOuterShadowBlur);
        dock.OuterShadowOpacity = Math.Clamp(dock.OuterShadowOpacity, DockSettings.MinOuterShadowOpacity, DockSettings.MaxOuterShadowOpacity);

        if (!Enum.TryParse(dock.GlassTint, out Models.DockGlassTint _))
            dock.GlassTint = nameof(Models.DockGlassTint.FollowTheme);
        if (!Enum.TryParse(dock.FlowSpeed, out Models.DockFlowSpeed _))
            dock.FlowSpeed = nameof(Models.DockFlowSpeed.Medium);

        if (dock.DockDpi is < 0.5 or > 6)
            dock.DockDpi = 1.0;
    }

    private static void SanitizeItem(ItemState item)
    {
        item.DisplayName ??= "";
        item.SourcePath ??= "";
        item.LaunchKind ??= "";
    }

    private string? TryBackup(string prefix)
    {
        try
        {
            var backup = Path.Combine(
                Directory,
                $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.json");

            File.Copy(FilePath, backup, overwrite: false);
            return backup;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"配置备份失败（{prefix}）：{ex.Message}");
            return null;
        }
    }

    private string? TryBackupBrokenFile() => TryBackup("settings.bad");
}

/// <summary>
/// 配置快照 + 手动保存。设置中心由 Save 按钮触发；退出应用时 Flush 兜底。
/// 不再做 800ms 自动落盘，避免“有未保存修改”状态被后台写入偷掉。
/// </summary>
public sealed class SettingsPersistence
{
    private readonly SettingsStore _store;
    private readonly Workspace _workspace;

    public SettingsPersistence(SettingsStore store, Workspace workspace)
    {
        _store = store;
        _workspace = workspace;
    }

    /// <summary>兼容旧调用；手动保存模式下无需暂停自动计时器。</summary>
    public void Pause() { }

    public void Resume() { }

    /// <summary>保存当前分组和全局项；其他分组保持其上次保存值。</summary>
    public void SaveCurrent(Collection? current)
    {
        _store.Save(BuildDocument());

        current?.MarkClean();
        _workspace.MarkGlobalClean();
    }

    /// <summary>保存所有分组（迁移、退出兜底）。</summary>
    public void SaveAll()
    {
        _store.Save(BuildDocument());
        _workspace.MarkAllClean();
    }

    public void Flush() => SaveAll();

    public AppSettingsDocument BuildDocument()
    {
        var document = new AppSettingsDocument
        {
            ActiveCollectionId = _workspace.ActiveCollectionId,
            Global = BuildGlobalState()
        };

        for (var groupIndex = 0; groupIndex < _workspace.Groups.Count; groupIndex++)
        {
            var group = _workspace.Groups[groupIndex];

            for (var collectionIndex = 0; collectionIndex < group.Collections.Count; collectionIndex++)
            {
                var collection = group.Collections[collectionIndex];

                var state = new CollectionState
                {
                    Id = collection.Id,
                    Name = collection.Name,
                    TabId = group.Id,
                    TabName = group.Name,
                    TabOrder = groupIndex,
                    CollectionOrder = collectionIndex,
                    Settings = BuildDockState(collection.Settings),
                    Apps = collection.Items.Select(BuildItemState).ToList()
                };

                document.Collections.Add(state);
            }
        }

        return document;
    }

    private GlobalState BuildGlobalState()
    {
        var global = _workspace.Global;

        return new GlobalState
        {
            AutoStart = global.IsAutoStartEnabled,
            PerformanceMode = global.PerformanceMode.ToString(),
            AutoDowngradeSeconds = global.AutoDowngradeSeconds,
            HighRefreshAlways = global.IsHighRefreshAlways,
            Theme = global.Theme.ToString(),
            HasSettingsWindowPosition = global.HasSettingsWindowPosition,
            SettingsWindowLeft = global.SettingsWindowLeft,
            SettingsWindowTop = global.SettingsWindowTop,
            SettingsWindowWidth = global.SettingsWindowWidth,
            SettingsWindowHeight = global.SettingsWindowHeight
        };
    }

    private static CollectionDockState BuildDockState(DockSettings dock)
    {
        return new CollectionDockState
        {
            HasPosition = dock.HasStoredPosition,
            DockScreenX = dock.LastScreenX,
            DockScreenY = dock.LastScreenY,
            DockMonitorDeviceName = dock.LastMonitorDevice,
            DockDpi = dock.LastDpi,
            DockLocked = dock.IsPositionLocked,
            DockZMode = dock.ZMode.ToString(),

            IconBaseSize = dock.IconBaseSize,
            IconCount = dock.IconCount,
            Spacing = dock.Spacing,
            TrayHeight = dock.TrayHeight,
            TrayCorner = dock.TrayCorner,
            TrayLength = dock.TrayLength,

            MaxScale = dock.MaxScale,
            InfluenceRadius = dock.InfluenceRadius,
            JumpHeight = dock.JumpHeight,
            MagnifyEnabled = dock.IsMagnifyEnabled,

            TrayTone = dock.TrayTone.ToString(),
            TrayTintOpacity = dock.TrayTintOpacity,
            ReflectionEnabled = dock.IsReflectionEnabled,
            ReflectionIntensity = dock.ReflectionIntensity,
            ReflectionStyle = dock.ReflectionStyle.ToString(),
            IconCornerRadius = dock.IconCornerRadius,
            BounceStrength = dock.BounceStrength.ToString(),

            GlassTint = dock.GlassTint.ToString(),
            GlassNoise = dock.GlassNoise,
            EdgeHighlight = dock.EdgeHighlight,
            InnerShadow = dock.InnerShadow,
            OuterShadowEnabled = dock.IsOuterShadowEnabled,
            OuterShadowBlur = dock.OuterShadowBlur,
            OuterShadowOpacity = dock.OuterShadowOpacity,
            FlowHighlightEnabled = dock.IsFlowHighlightEnabled,
            FlowSpeed = dock.FlowSpeed.ToString(),

            EntryEffectEnabled = dock.IsEntryEffectEnabled
        };
    }

    private static ItemState BuildItemState(AppItem item)
    {
        return new ItemState
        {
            DisplayName = item.DisplayName,
            SourcePath = item.SourcePath,
            TargetPath = item.TargetPath,
            Arguments = item.Arguments,
            LaunchKind = item.LaunchKind.ToString(),
            AppUserModelId = item.AppUserModelId,
            IsSystemDefault = item.IsSystemDefault
        };
    }
}
