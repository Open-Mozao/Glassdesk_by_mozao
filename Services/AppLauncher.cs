using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using GlassDesk.Models;

namespace GlassDesk.Services;

/// <summary>启动结果：不抛异常，所有失败都以枚举 + 文案返回，由 DockWindow 决定怎么提示。</summary>
public enum LaunchStatus
{
    /// <summary>没有启动新进程，把已经在运行的实例切到了前台。</summary>
    Activated,

    Success,
    NeedsAdmin,
    NotFound,
    Error
}

/// <param name="Status">结果类型。</param>
/// <param name="Message">给用户看的短文案（不超过一行）。</param>
/// <param name="Detail">给日志用的细节（实际尝试的路径 / 异常消息）。</param>
public sealed record LaunchResult(LaunchStatus Status, string Message, string Detail = "", int ProcessId = 0)
{
    public bool IsSuccess => Status is LaunchStatus.Success or LaunchStatus.Activated;
}

/// <summary>
/// 点击启动的唯一入口（阶段 8 · 启动修复）。
/// 按 LaunchKind 分派：Exe / Shortcut / Uwp / Folder / Unknown。
///
/// 关键点：
///   - UWP 没有传统 exe 路径，必须 explorer.exe shell:AppsFolder\AUMID，直接 Process.Start(path) 必然失败；
///   - .lnk 优先交给 Shell（保留工作目录、相对参数、Shell 扩展），失败才回退“目标 + Arguments”；
///   - 失败不静默：返回 LaunchResult，并写 %AppData%\GlassDesk\launch.log；
///   - 不自动提权（不设置 Verb=runas），UAC 被拒时返回 NeedsAdmin。
/// </summary>
public static class AppLauncher
{
    private const string NotFoundMessage = "目标不存在，可能已被移动或卸载";
    private const string AdminMessage = "该应用需要管理员权限，请手动以管理员身份运行";
    private const int ErrorCancelled = 1223;   // UAC 被用户取消 / 拒绝
    private const int ErrorAccessDenied = 5;

    // —— 单实例检测 ——
    private const int DuplicateCooldownMs = 2500;
    private static readonly object LaunchGate = new();
    private static readonly HashSet<string> PendingLaunches = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, long> RecentLaunches = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 同步启动入口：先检测同进程窗口并激活；没有才真正启动。
    /// 调用方应放到后台线程，避免 Shell 启动或 500ms 等待卡住 UI。
    /// </summary>
    public static LaunchResult ActivateOrLaunch(AppItem item)
    {
        var resolved = LaunchKindResolver.Resolve(item.SourcePath, item.TargetPath);
        // 默认系统项显式标了 ShellFolder / SystemExe；即使 resolver 把 notepad.exe 判成 Exe，也以显式类型为准
        var kind = item.LaunchKind is AppLaunchKind.ShellFolder or AppLaunchKind.SystemExe
            ? item.LaunchKind
            : resolved.Kind == AppLaunchKind.Unknown ? item.LaunchKind : resolved.Kind;
        var aumid = string.IsNullOrWhiteSpace(item.AppUserModelId) ? resolved.Aumid : item.AppUserModelId;

        ClickTrace.Log($"LAUNCH_START app={item.DisplayName} resolvedKind={resolved.Kind} effectiveKind={kind} source={item.SourcePath} target={item.TargetPath ?? "-"} args={item.Arguments ?? "-"} aumid={aumid ?? "-"}");

        var key = $"{item.SourcePath}|{item.TargetPath}";
        if (!TryBeginLaunch(key))
        {
            ClickTrace.Log($"DUPLICATE_CLICK app={item.DisplayName} key={key} -> ignored（等待窗口出现）");
            return new LaunchResult(LaunchStatus.Activated, "刚刚已启动，正在等待应用窗口出现", key);
        }

        try
        {
            // 只对 Exe / Shortcut 做单实例检测；UWP、Folder、Unknown 交给系统 / Shell。
            if (kind is AppLaunchKind.Exe or AppLaunchKind.Shortcut or AppLaunchKind.SystemExe)
            {
                var existing = TryActivateExisting(item);
                if (existing is not null)
                {
                    LaunchLog.Record(item, kind, null, existing, null);
                    return existing;
                }
            }

            var result = Dispatch(item, kind, aumid);
            if (result.IsSuccess)
                MarkStarted(key);

            return result;
        }
        catch (Exception ex)
        {
            // 兜底：任何没被分支内部消化的异常也要变成可见的失败，不允许静默
            var result = new LaunchResult(LaunchStatus.Error, $"启动失败：{ex.Message}", ex.Message);
            ClickTrace.Log($"LAUNCH_THROW kind={kind} {ex.GetType().Name}: {ex.Message}");
            LaunchLog.Record(item, kind, null, result, ex);
            return result;
        }
        finally
        {
            EndLaunch(key);
        }
    }

    /// <summary>兼容旧调用点：统一走“检测并激活”。</summary>
    public static LaunchResult Launch(AppItem item) => ActivateOrLaunch(item);

    private static LaunchResult Dispatch(AppItem item, AppLaunchKind kind, string? aumid)
    {
        LaunchResult result;
        string? resolvedPath;

        switch (kind)
        {
            case AppLaunchKind.Exe:
                resolvedPath = PickExePath(item);
                result = StartFile(resolvedPath, item.Arguments);
                break;

            case AppLaunchKind.Shortcut:
                result = StartShortcut(item, out resolvedPath);
                break;

            case AppLaunchKind.Uwp:
                result = StartUwp(aumid, out resolvedPath);
                break;

            case AppLaunchKind.Folder:
                resolvedPath = item.SourcePath;
                result = StartFolder(resolvedPath);
                break;

            case AppLaunchKind.ShellFolder:
                resolvedPath = item.TargetPath ?? "explorer.exe";
                result = StartShellFolder(item.Arguments ?? item.SourcePath);
                break;

            case AppLaunchKind.SystemExe:
                result = StartSystemExe(item, aumid, out resolvedPath);
                break;

            default:
                resolvedPath = string.IsNullOrWhiteSpace(item.TargetPath) ? item.SourcePath : item.TargetPath;
                result = StartUnknown(resolvedPath, item.Arguments);
                break;
        }

        LaunchLog.Record(item, kind, resolvedPath, result, null);
        return result;
    }

    private static bool TryBeginLaunch(string key)
    {
        lock (LaunchGate)
        {
            var now = Environment.TickCount64;

            // 顺手清掉过期项，字典不会无限增长
            foreach (var stale in RecentLaunches.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray())
                RecentLaunches.Remove(stale);

            if (PendingLaunches.Contains(key))
                return false;

            if (RecentLaunches.TryGetValue(key, out var until) && until > now)
                return false;

            PendingLaunches.Add(key);
            return true;
        }
    }

    private static void EndLaunch(string key)
    {
        lock (LaunchGate)
            PendingLaunches.Remove(key);
    }

    private static void MarkStarted(string key)
    {
        lock (LaunchGate)
            RecentLaunches[key] = Environment.TickCount64 + DuplicateCooldownMs;
    }

    /// <summary>
    /// 找出目标进程并激活主窗口；返回 null 表示“没有找到已运行实例”，调用方继续启动。
    /// 目标进程存在但始终没有主窗口时不再启动新实例，避免网易云 + BetterNCM 这类应用被二次拉起。
    /// </summary>
    private static LaunchResult? TryActivateExisting(AppItem item)
    {
        var names = BuildProcessNames(item);
        if (names.Count == 0)
        {
            ClickTrace.Log($"PROCESS_LOOKUP app={item.DisplayName} -> 无可匹配进程名");
            return null;
        }

        ClickTrace.Log($"PROCESS_LOOKUP app={item.DisplayName} candidates={string.Join(",", names)}");

        var found = new Dictionary<int, Process>();
        foreach (var name in names)
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    if (process.Id > 0)
                        found[process.Id] = process;
                }
            }
            catch (Exception ex)
            {
                ClickTrace.Log($"PROCESS_LOOKUP ERROR name={name} {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (found.Count == 0)
        {
            ClickTrace.Log($"PROCESS_LOOKUP app={item.DisplayName} -> 未找到进程，启动新实例");
            return null;
        }

        ClickTrace.Log($"PROCESS_FOUND app={item.DisplayName} " +
                       string.Join("; ", found.Values.Select(p => $"{p.ProcessName}#{p.Id}")));

        var target = found.Values.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);

        // 进程可能刚启动，窗口还没创建：等 500ms 再刷新一次
        if (target is null)
        {
            ClickTrace.Log($"PROCESS_FOUND_NO_WINDOW app={item.DisplayName} -> 等待 500ms 重试");
            Thread.Sleep(500);

            foreach (var process in found.Values)
            {
                try { process.Refresh(); }
                catch (Exception ex) { ClickTrace.Log($"PROCESS_REFRESH ERROR {process.Id} {ex.GetType().Name}: {ex.Message}"); }
            }

            target = found.Values.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
        }

        if (target is null)
        {
            var first = found.Values.First();
            var detail = $"进程已在后台运行（{first.ProcessName}#{first.Id}），但没有可激活的主窗口";
            ClickTrace.Log($"PROCESS_NO_WINDOW app={item.DisplayName} -> {detail}");
            return new LaunchResult(LaunchStatus.Error, "应用已在后台运行，但未找到可激活的窗口", detail, first.Id);
        }

        var activation = WindowHelper.Activate(target.MainWindowHandle);
        var detailLine = $"进程={target.ProcessName}#{target.Id} hwnd=0x{target.MainWindowHandle.ToInt64():X} {activation.Detail}";
        ClickTrace.Log($"ACTIVATE app={item.DisplayName} -> {(activation.Success ? "成功" : "失败")} {detailLine}");

        if (activation.Success)
            return new LaunchResult(LaunchStatus.Activated,
                activation.Restored ? "已还原并切换到已运行的窗口" : "已切换到已运行的窗口",
                detailLine, target.Id);

        return new LaunchResult(LaunchStatus.Error,
            "已找到运行中的窗口，但系统拒绝了前台切换", detailLine, target.Id);
    }

    /// <summary>
    /// 候选进程名：目标 exe 的文件名 + .lnk 自身的文件名。
    /// 有些快捷方式从 launcher.exe 拉起 main.exe，只匹配目标名会漏，所以两边都试。
    /// </summary>
    private static List<string> BuildProcessNames(AppItem item)
    {
        var names = new List<string>();

        void AddName(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            var trimmed = path.Trim();
            if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                var stem = Path.GetFileNameWithoutExtension(trimmed);
                if (!string.IsNullOrWhiteSpace(stem) &&
                    !names.Contains(stem, StringComparer.OrdinalIgnoreCase))
                    names.Add(stem);
            }
            catch
            {
                // 非法路径字符直接跳过这个候选，不影响另一条
            }
        }

        AddName(item.TargetPath);
        AddName(item.SourcePath);
        return names;
    }
    // ———————————————————— 各类型实现 ————————————————————

    private static string PickExePath(AppItem item)
    {
        // .lnk 已经解析出 .exe 时 LaunchKind 仍是 Shortcut，不会走到这里
        if (!string.IsNullOrWhiteSpace(item.TargetPath) && File.Exists(item.TargetPath))
            return item.TargetPath!;
        return item.SourcePath;
    }

    private static LaunchResult StartFile(string path, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(path))
            return NotFound("-");

        if (!File.Exists(path))
        {
            // 目录也可能被错误标成 Exe，兜一下再判 NotFound
            return Directory.Exists(path)
                ? StartFolder(path)
                : new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, path);
        }

        var startInfo = new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            Arguments = arguments ?? string.Empty
        };

        // 工作目录检查：目录不存在就不设置（保持系统默认），避免 ProcessStartInfo 再抛一次
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            startInfo.WorkingDirectory = directory;
        else
            AppLog.Warn($"工作目录不存在，改用默认目录：{path}");

        return Execute(startInfo, path);
    }

    private static LaunchResult StartShortcut(AppItem item, out string? resolvedPath)
    {
        var lnk = item.SourcePath;
        resolvedPath = lnk;

        if (!File.Exists(lnk))
            return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, lnk);

        // 1) 首选交给 Shell：.lnk 里的工作目录、相对参数、Shell 扩展都能被正确处理
        var shellResult = Execute(new ProcessStartInfo(lnk) { UseShellExecute = true }, lnk);
        ClickTrace.Log($"SHORTCUT shell start {lnk} -> {shellResult.Status} {shellResult.Message}");
        if (shellResult.IsSuccess)
            return shellResult;

        // UAC 已经弹过一次并失败：不要再用目标路径二次触发提权
        if (shellResult.Status == LaunchStatus.NeedsAdmin)
            return shellResult;

        // 2) 回退：解析出的目标 + Arguments（Arguments 必须传，不能只启目标 exe）
        var target = item.TargetPath;
        if (string.IsNullOrWhiteSpace(target) || LaunchKindResolver.TryParseAppsFolder(target) is not null)
        {
            // 没有可用目标（UWP 快捷方式 / 解析失败）→ 保留 Shell 的失败结果
            return shellResult;
        }

        resolvedPath = target;

        if (!File.Exists(target) && !Directory.Exists(target))
            return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, target);

        var fallbackInfo = new ProcessStartInfo(target)
        {
            UseShellExecute = true,
            Arguments = item.Arguments ?? string.Empty
        };

        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            fallbackInfo.WorkingDirectory = directory;

        var fallback = Execute(fallbackInfo, target);
        if (fallback.IsSuccess)
            return new LaunchResult(LaunchStatus.Success, "已启动（快捷方式回退到目标）", target);

        // 两次都失败：回退结果通常更有信息量（目标不存在 / 权限）
        return fallback;
    }

    private static LaunchResult StartShellFolder(string shellArgument)
    {
        if (string.IsNullOrWhiteSpace(shellArgument))
            return new LaunchResult(LaunchStatus.NotFound, "系统位置参数为空", "-");

        var startInfo = new ProcessStartInfo("explorer.exe", shellArgument.Trim())
        {
            UseShellExecute = true
        };

        return Execute(startInfo, $"explorer.exe {shellArgument.Trim()}");
    }

    private static LaunchResult StartSystemExe(AppItem item, string? fallbackAumid, out string? resolvedPath)
    {
        resolvedPath = SystemExecutableResolver.Resolve(item.TargetPath)
                        ?? SystemExecutableResolver.Resolve(item.SourcePath);

        if (resolvedPath is not null)
            return StartFile(resolvedPath, item.Arguments);

        // calc.exe / snippingtool.exe 在部分系统上是 Store 执行别名，找不到时回退 UWP
        if (!string.IsNullOrWhiteSpace(fallbackAumid))
        {
            var uwp = StartUwp(fallbackAumid, out var usedAumid);
            resolvedPath = usedAumid;
            return uwp;
        }

        return new LaunchResult(LaunchStatus.NotFound, "当前系统未找到该应用", item.SourcePath);
    }

    private static LaunchResult StartUwp(string? aumid, out string? usedAumid)
    {
        usedAumid = NormalizeAumid(aumid);
        if (string.IsNullOrWhiteSpace(usedAumid))
            return new LaunchResult(LaunchStatus.Error, "未能解析该 UWP 应用的 AppUserModelID", aumid ?? "-");

        var startInfo = new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{usedAumid}")
        {
            UseShellExecute = true
        };

        return Execute(startInfo, $"shell:AppsFolder\\{usedAumid}");
    }

    private static LaunchResult StartFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, path ?? "-");

        return Execute(new ProcessStartInfo(path) { UseShellExecute = true }, path);
    }

    private static LaunchResult StartUnknown(string path, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, "-");

        // 协议链接（steam:// / mailto: 等）磁盘上不存在是正常的，直接交给 Shell
        var looksLikeUri = path.Contains("://", StringComparison.Ordinal)
                           || path.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

        if (!looksLikeUri && !File.Exists(path) && !Directory.Exists(path))
            return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, path);

        var startInfo = new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            Arguments = arguments ?? string.Empty
        };

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            startInfo.WorkingDirectory = directory;

        return Execute(startInfo, path);
    }

    // ———————————————————— 公共启动与异常映射 ————————————————————

    private static LaunchResult Execute(ProcessStartInfo startInfo, string displayPath)
    {
        try
        {
            ClickTrace.Log($"PROCESS_START file={startInfo.FileName} args={startInfo.Arguments} wd={startInfo.WorkingDirectory} shell={startInfo.UseShellExecute}");
            var process = Process.Start(startInfo);
            var pid = process?.Id ?? 0;
            process?.Dispose();
            ClickTrace.Log($"PROCESS_START OK pid={pid} path={displayPath}");
            return new LaunchResult(LaunchStatus.Success, "已启动", displayPath, pid);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is ErrorCancelled or ErrorAccessDenied)
        {
            ClickTrace.Log($"PROCESS_START NEEDS_ADMIN path={displayPath} win32={ex.NativeErrorCode} msg={ex.Message}");
            return new LaunchResult(LaunchStatus.NeedsAdmin, AdminMessage,
                $"{displayPath} :: Win32 {ex.NativeErrorCode}: {ex.Message}");
        }
        catch (FileNotFoundException ex)
        {
            ClickTrace.Log($"PROCESS_START NOT_FOUND path={displayPath} {ex.Message}");
            return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, $"{displayPath} :: {ex.Message}");
        }
        catch (DirectoryNotFoundException ex)
        {
            ClickTrace.Log($"PROCESS_START NOT_FOUND(path) path={displayPath} {ex.Message}");
            return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, $"{displayPath} :: {ex.Message}");
        }
        catch (Win32Exception ex)
        {
            // 2 = ERROR_FILE_NOT_FOUND，3 = ERROR_PATH_NOT_FOUND
            if (ex.NativeErrorCode is 2 or 3)
            {
                ClickTrace.Log($"PROCESS_START NOT_FOUND(win32={ex.NativeErrorCode}) path={displayPath} {ex.Message}");
                return new LaunchResult(LaunchStatus.NotFound, NotFoundMessage, $"{displayPath} :: {ex.Message}");
            }

            ClickTrace.Log($"PROCESS_START ERROR(win32={ex.NativeErrorCode}) path={displayPath} {ex.Message}");
            return new LaunchResult(LaunchStatus.Error, $"启动失败：{ex.Message}", $"{displayPath} :: {ex.Message}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            ClickTrace.Log($"PROCESS_START ERROR {ex.GetType().Name} path={displayPath} {ex.Message}");
            return new LaunchResult(LaunchStatus.Error, $"启动失败：{ex.Message}", $"{displayPath} :: {ex.Message}");
        }
    }

    private static LaunchResult NotFound(string path)
        => new(LaunchStatus.NotFound, NotFoundMessage, path);

    private static string? NormalizeAumid(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid))
            return null;

        var fromShell = LaunchKindResolver.TryParseAppsFolder(aumid);
        return (fromShell ?? aumid).Trim();
    }
}
