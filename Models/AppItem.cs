using System.IO;
using System.Windows.Media;
using GlassDesk.Services;

namespace GlassDesk.Models;

/// <summary>启动类型：决定点击时走哪条启动链路（阶段 8 · 启动修复）。</summary>
public enum AppLaunchKind
{
    /// <summary>可直接执行的文件（.exe）。</summary>
    Exe,

    /// <summary>快捷方式（.lnk），启动时优先交给 Shell，失败再回退目标 + Arguments。</summary>
    Shortcut,

    /// <summary>UWP / Store 应用，必须用 shell:AppsFolder\AUMID 打开，没有传统 exe 路径。</summary>
    Uwp,

    /// <summary>文件夹，直接交给 Shell 打开。</summary>
    Folder,

    /// <summary>Shell 命名空间位置，例如 shell:MyComputerFolder / ms-settings:。</summary>
    ShellFolder,

    /// <summary>系统自带命令（notepad / calc 等），运行时按 PATH 解析。</summary>
    SystemExe,

    /// <summary>无法判定，先按 Shell 直接启动。</summary>
    Unknown
}

/// <summary>
/// 一个快捷方式 / 可执行文件的展示项。
/// 图标由后台 STA 线程异步填充，属性变更通过 ObservableObject 通知界面。
/// </summary>
public sealed class AppItem : ObservableObject
{
    private string _displayName;
    private ImageSource? _icon;
    private string? _targetPath;
    private string? _appUserModelId;
    private AppLaunchKind _launchKind = AppLaunchKind.Unknown;
    private bool _isLaunchable = true;
    private string? _unavailableReason;
    private bool _isIconPending = true;
    private bool _isSystemDefault;

    public AppItem(string sourcePath)
    {
        SourcePath = sourcePath;
        _displayName = SafeFileName(sourcePath);
    }

    private static string SafeFileName(string sourcePath)
    {
        try
        {
            var name = Path.GetFileNameWithoutExtension(sourcePath);
            return string.IsNullOrWhiteSpace(name) ? sourcePath : name;
        }
        catch (ArgumentException)
        {
            return sourcePath;
        }
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>是否是首次启动生成/手动恢复的系统默认项；用户删除后不再自动恢复。</summary>
    public bool IsSystemDefault
    {
        get => _isSystemDefault;
        set => SetProperty(ref _isSystemDefault, value);
    }

    /// <summary>用户拖入的原始文件（.lnk 或 .exe）。</summary>
    public string SourcePath { get; }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    /// <summary>.lnk 解析出的目标路径；.exe 就是自身路径。</summary>
    public string? TargetPath
    {
        get => _targetPath;
        set
        {
            if (SetProperty(ref _targetPath, value))
                OnPropertyChanged(nameof(ToolTipText));
        }
    }

    public string? Arguments { get; set; }

    /// <summary>
    /// 启动类型。图标加载阶段由 LaunchKindResolver 判定；
    /// 启动时 AppLauncher 会再判定一次（防止旧配置里没有这个字段）。
    /// </summary>
    public AppLaunchKind LaunchKind
    {
        get => _launchKind;
        set
        {
            if (SetProperty(ref _launchKind, value))
                OnPropertyChanged(nameof(ToolTipText));
        }
    }

    /// <summary>UWP 的 AppUserModelID（只在 LaunchKind = Uwp 时有值）。</summary>
    public string? AppUserModelId
    {
        get => _appUserModelId;
        set
        {
            if (SetProperty(ref _appUserModelId, value))
                OnPropertyChanged(nameof(ToolTipText));
        }
    }

    /// <summary>是否还能启动；false 时 Dock 图标变灰，但条目本身保留、不删数据。</summary>
    public bool IsLaunchable
    {
        get => _isLaunchable;
        private set
        {
            if (!SetProperty(ref _isLaunchable, value))
                return;

            OnPropertyChanged(nameof(IsUnavailable));
            OnPropertyChanged(nameof(ToolTipText));
        }
    }

    /// <summary>IsLaunchable 的取反，专供 IconItem 的失效蒙版绑定（避免额外转换器）。</summary>
    public bool IsUnavailable => !_isLaunchable;

    /// <summary>失效原因（写进日志和提示，例如「目标不存在，可能已被移动或卸载」）。</summary>
    public string? UnavailableReason
    {
        get => _unavailableReason;
        private set
        {
            if (SetProperty(ref _unavailableReason, value))
                OnPropertyChanged(nameof(ToolTipText));
        }
    }

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (SetProperty(ref _icon, value))
                OnPropertyChanged(nameof(HasIcon));

            // 即使最终没取到图标（null），也要结束 pending，让界面落到首字母占位
            IsIconPending = false;
        }
    }

    /// <summary>图标是否还在后台提取（用于显示占位首字母）。</summary>
    public bool IsIconPending
    {
        get => _isIconPending;
        private set => SetProperty(ref _isIconPending, value);
    }

    public bool HasIcon => _icon is not null;

    /// <summary>标记为失效（图标变灰，不删条目）。</summary>
    public void MarkUnavailable(string reason)
    {
        IsLaunchable = false;
        UnavailableReason = reason;
    }

    /// <summary>启动成功 / 路径恢复后清除失效标记。</summary>
    public void ClearUnavailable()
    {
        IsLaunchable = true;
        UnavailableReason = null;
    }

    /// <summary>
    /// 按当前 LaunchKind 做一次存在性检查（UWP 没有磁盘路径，跳过）。
    /// 目录、.exe 用 TargetPath（没有就用 SourcePath）；快捷方式同时检查 .lnk 与解析出的目标。
    /// 只在加载 / 启动失败时调用，不做磁盘轮询。
    /// </summary>
    public void RefreshAvailability()
    {
        if (LaunchKind == AppLaunchKind.Uwp)
        {
            ClearUnavailable();
            return;
        }

        if (LaunchKind == AppLaunchKind.ShellFolder)
        {
            // shell 命名空间由系统提供，不依赖某台电脑的磁盘路径
            ClearUnavailable();
            return;
        }

        bool exists;

        switch (LaunchKind)
        {
            case AppLaunchKind.Exe:
            {
                var probe = string.IsNullOrWhiteSpace(TargetPath) ? SourcePath : TargetPath!;
                exists = IsShellPath(probe) || PathExists(probe);
                break;
            }

            case AppLaunchKind.Shortcut:
            {
                // 快捷方式本身在，但解析出的目标被移走 → 同样算失效（重启后也能提前标灰）
                exists = PathExists(SourcePath);
                if (exists && !string.IsNullOrWhiteSpace(TargetPath) && !IsShellPath(TargetPath!))
                    exists = PathExists(TargetPath!);
                break;
            }

            case AppLaunchKind.SystemExe:
            {
                // 优先信任已解析路径；失效后按命令名重新查 PATH，最后看 UWP 回退是否存在
                exists = SystemExecutableResolver.Resolve(TargetPath) is not null
                         || SystemExecutableResolver.Resolve(SourcePath) is not null
                         || !string.IsNullOrWhiteSpace(AppUserModelId);
                break;
            }

            default:
                exists = IsShellPath(SourcePath) || PathExists(SourcePath);
                break;
        }

        if (exists)
            ClearUnavailable();
        else
            MarkUnavailable("目标不存在，可能已被移动或卸载");
    }

    private static bool PathExists(string path)
        => File.Exists(path) || Directory.Exists(path);

    private static bool IsShellPath(string path)
        => path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
           || path.StartsWith("::{", StringComparison.Ordinal);

    public string ToolTipText
    {
        get
        {
            var path = string.IsNullOrEmpty(_targetPath) ? SourcePath : _targetPath!;
            var kind = LaunchKind switch
            {
                AppLaunchKind.Exe => "可执行文件",
                AppLaunchKind.Shortcut => "快捷方式",
                AppLaunchKind.Uwp => "UWP 应用",
                AppLaunchKind.Folder => "文件夹",
                AppLaunchKind.ShellFolder => "系统位置",
                AppLaunchKind.SystemExe => "系统应用",
                _ => "未知类型"
            };

            var text = $"{_displayName}\n{path}\n启动类型：{kind}";
            if (!IsLaunchable && !string.IsNullOrEmpty(UnavailableReason))
                text += $"\n⚠ {UnavailableReason}";

            return text;
        }
    }

    public string Initial =>
        string.IsNullOrEmpty(_displayName) ? "?" : _displayName[..1].ToUpperInvariant();

    /// <summary>复制条目元数据和当前图标，用于「丢弃未保存修改」的快照。</summary>
    public AppItem CloneForSnapshot()
    {
        var clone = new AppItem(SourcePath)
        {
            DisplayName = DisplayName,
            TargetPath = TargetPath,
            Arguments = Arguments,
            LaunchKind = LaunchKind,
            AppUserModelId = AppUserModelId,
            IsSystemDefault = IsSystemDefault,
            Icon = Icon
        };

        if (!IsLaunchable && !string.IsNullOrEmpty(UnavailableReason))
            clone.MarkUnavailable(UnavailableReason!);

        return clone;
    }
}
