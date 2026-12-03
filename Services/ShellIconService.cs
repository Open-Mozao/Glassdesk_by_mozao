using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using GlassDesk.Interop;

namespace GlassDesk.Services;

internal sealed record ShellItemInfo(
    string TargetPath,
    string? Arguments,
    ImageSource? Icon,
    Models.AppLaunchKind LaunchKind = Models.AppLaunchKind.Unknown,
    string? AppUserModelId = null);

/// <summary>
/// 单线程 STA 工作队列：解析 .lnk 目标 + 提取 128px 图标。
/// 所有 Shell/COM 调用都在这条后台线程里完成，UI 线程不做任何文件 I/O。
/// </summary>
internal sealed class ShellIconService : IDisposable
{
    /// <summary>图标解码上限；不允许请求原图。</summary>
    public const int IconPixelSize = 128;

    private readonly BlockingCollection<WorkItem> _queue = new();
    private readonly Thread _worker;
    private volatile bool _disposed;

    public ShellIconService()
    {
        _worker = new Thread(Pump)
        {
            IsBackground = true,
            Name = "GlassDesk.ShellIcon"
        };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    public Task<ShellItemInfo> InspectAsync(string sourcePath)
        => Enqueue(sourcePath, null);

    /// <summary>默认系统项：从 shell 命名空间 / PATH 解析图标，不依赖用户本机快捷方式。</summary>
    public Task<ShellItemInfo> InspectSystemAsync(Models.AppItem item)
        => Enqueue(item.SourcePath, item);

    private Task<ShellItemInfo> Enqueue(string sourcePath, Models.AppItem? item)
    {
        var completion = new TaskCompletionSource<ShellItemInfo>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        if (_disposed)
        {
            completion.TrySetResult(item is null
                ? new ShellItemInfo(sourcePath, null, null)
                : new ShellItemInfo(item.TargetPath ?? "", item.Arguments, null, item.LaunchKind, item.AppUserModelId));
            return completion.Task;
        }

        try
        {
            _queue.Add(new WorkItem(sourcePath, item, completion));
        }
        catch (InvalidOperationException)
        {
            completion.TrySetResult(item is null
                ? new ShellItemInfo(sourcePath, null, null)
                : new ShellItemInfo(item.TargetPath ?? "", item.Arguments, null, item.LaunchKind, item.AppUserModelId));
        }

        return completion.Task;
    }

    private void Pump()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            ShellItemInfo info;
            try
            {
                info = work.Item is null ? Probe(work.SourcePath) : ProbeSystem(work.Item);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"图标提取失败 {work.SourcePath}: {ex}");
                info = new ShellItemInfo(work.SourcePath, null, null);
            }

            work.Completion.TrySetResult(info);
        }
    }

    private static ShellItemInfo Probe(string sourcePath)
    {
        var (target, arguments) = ResolveShortcut(sourcePath);
        var (kind, aumid) = LaunchKindResolver.Resolve(sourcePath, target);

        // 优先用解析出的目标取图标，避免 .lnk 的箭头角标；目标不存在时退回快捷方式本身。
        // UWP 的 shell:AppsFolder 虚拟路径不能直接给 ShellIcon，直接用快捷方式本身。
        var iconSource = kind == Models.AppLaunchKind.Uwp ? sourcePath : target;
        if (!File.Exists(iconSource))
            iconSource = sourcePath;

        var icon = ShellIcon.Extract(iconSource, IconPixelSize);
        icon ??= ShellIcon.Extract(sourcePath, IconPixelSize);

        return new ShellItemInfo(target, arguments, icon, kind, aumid);
    }

    private static ShellItemInfo ProbeSystem(Models.AppItem item)
    {
        if (item.LaunchKind == Models.AppLaunchKind.ShellFolder)
        {
            var icon = ShellIcon.Extract(ShellFolderIconPath(item.SourcePath), IconPixelSize)
                       ?? FallbackIcon();

            return new ShellItemInfo(item.TargetPath ?? "explorer.exe", item.Arguments, icon,
                item.LaunchKind, item.AppUserModelId);
        }

        if (item.LaunchKind == Models.AppLaunchKind.SystemExe)
        {
            var resolved = SystemExecutableResolver.Resolve(item.TargetPath)
                           ?? SystemExecutableResolver.Resolve(item.SourcePath);

            var iconSource = resolved;
            if (string.IsNullOrWhiteSpace(iconSource) && !string.IsNullOrWhiteSpace(item.AppUserModelId))
                iconSource = $@"shell:AppsFolder\{item.AppUserModelId}";

            var icon = string.IsNullOrWhiteSpace(iconSource)
                ? null
                : ShellIcon.Extract(iconSource, IconPixelSize);
            icon ??= FallbackIcon();

            return new ShellItemInfo(resolved ?? "", item.Arguments, icon,
                item.LaunchKind, item.AppUserModelId);
        }

        return Probe(item.SourcePath);
    }

    /// <summary>解析不到系统应用图标时的占位：取系统 Explorer 图标，不写死用户应用路径。</summary>
    private static ImageSource? FallbackIcon()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var explorer = Path.Combine(windows, "explorer.exe");
        return File.Exists(explorer) ? ShellIcon.Extract(explorer, IconPixelSize) : null;
    }

    private static string ShellFolderIconPath(string sourcePath)
    {
        var key = sourcePath.Trim().TrimEnd(':').ToLowerInvariant();
        return key switch
        {
            "shell:mycomputerfolder" => "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
            "shell:recyclebinfolder" => "::{645FF040-5081-101B-9F08-00AA002F954E}",
            "shell:controlpanelfolder" => "::{26EE0668-A00A-44D7-9371-BEB064C98683}",
            "shell:ms-settings" => @"shell:AppsFolder\Microsoft.Windows.Settings_8wekyb3d8bbwe!App",
            _ => sourcePath
        };
    }

    /// <summary>用 WScript.Shell 解析 .lnk；非 .lnk 直接返回自身路径。</summary>
    private static (string Target, string? Arguments) ResolveShortcut(string sourcePath)
    {
        if (!sourcePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return (sourcePath, null);

        object? shell = null;
        object? shortcut = null;

        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return (sourcePath, null);

            shell = Activator.CreateInstance(shellType);
            shortcut = ((dynamic)shell!).CreateShortcut(sourcePath);

            var target = (string)((dynamic)shortcut).TargetPath;
            var arguments = (string)((dynamic)shortcut).Arguments;

            if (string.IsNullOrWhiteSpace(target))
                return (sourcePath, null);

            return (target, string.IsNullOrWhiteSpace(arguments) ? null : arguments);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"解析快捷方式失败 {sourcePath}: {ex.Message}");
            return (sourcePath, null);
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
                Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.FinalReleaseComObject(shell);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _queue.CompleteAdding();
        _worker.Join(TimeSpan.FromSeconds(3));
        _queue.Dispose();
    }

    private sealed record WorkItem(string SourcePath, Models.AppItem? Item, TaskCompletionSource<ShellItemInfo> Completion);
}
