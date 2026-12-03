using System.IO;
using GlassDesk.Models;

namespace GlassDesk.Services;

/// <summary>
/// 启动类型判定（阶段 8 · 启动修复）。
/// 只做纯字符串 / 文件系统判断，不碰 Shell（.lnk 的目标由 ShellIconService 先解析好再传进来）。
///
/// 判定顺序（顺序本身很重要）：
///   1. shell:AppsFolder\ 前缀（源路径或解析出的目标）→ Uwp，并剥出 AUMID
///   2. shell: 命名空间 → ShellFolder
///   3. 目录存在 → Folder
///   4. 源路径 .lnk → Shortcut（即使目标是个 .exe，也保持 Shortcut：Shell 才能正确处理工作目录/相对参数）
///   5. 源路径或目标 .exe → Exe
///   6. 形如 "包名!App" 的 AUMID（含 '!'、不含路径分隔符）→ Uwp
///   7. 其余 → Unknown
/// </summary>
internal static class LaunchKindResolver
{
    private const string AppsFolderPrefix = @"shell:AppsFolder\";

    public static (AppLaunchKind Kind, string? Aumid) Resolve(string sourcePath, string? targetPath)
    {
        // 1. 显式 shell:AppsFolder\AUMID（拖入的 UWP 快捷方式、或 .lnk 解析出的目标）
        var fromSource = TryParseAppsFolder(sourcePath);
        if (fromSource is not null)
            return (AppLaunchKind.Uwp, fromSource);

        var fromTarget = TryParseAppsFolder(targetPath);
        if (fromTarget is not null)
            return (AppLaunchKind.Uwp, fromTarget);

        // 2. Shell 命名空间（shell:MyComputerFolder / shell:ms-settings:）
        if (!string.IsNullOrWhiteSpace(sourcePath) &&
            sourcePath.Trim().StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return (AppLaunchKind.ShellFolder, null);

        // 3. 目录
        if (Directory.Exists(sourcePath))
            return (AppLaunchKind.Folder, null);

        // 3. 快捷方式保持 Shortcut（.lnk 指向 .exe 也是 Shortcut）
        if (HasExtension(sourcePath, ".lnk"))
            return (AppLaunchKind.Shortcut, null);

        // 4. 可执行文件
        if (HasExtension(sourcePath, ".exe"))
            return (AppLaunchKind.Exe, null);
        if (HasExtension(targetPath, ".exe"))
            return (AppLaunchKind.Exe, null);

        // 5. 裸 AUMID（"Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"）
        if (LooksLikeAumid(sourcePath))
            return (AppLaunchKind.Uwp, sourcePath.Trim());
        if (LooksLikeAumid(targetPath))
            return (AppLaunchKind.Uwp, targetPath!.Trim());

        // 6. 其它（.bat / .url / 协议链接等）交给 Shell 先试
        return (AppLaunchKind.Unknown, null);
    }

    /// <summary>把 "shell:AppsFolder\xxx" 剥成 "xxx"；不是这个前缀返回 null。</summary>
    public static string? TryParseAppsFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var trimmed = path.Trim();
        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            var index = trimmed.IndexOf('\\');
            if (index >= 0 && index + 1 < trimmed.Length)
            {
                var rest = trimmed[(index + 1)..].Trim();
                return rest.Length == 0 ? null : rest;
            }
        }

        return null;
    }

    private static bool HasExtension(string? path, string extension)
        => !string.IsNullOrWhiteSpace(path)
           && path.Trim().EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeAumid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var v = value.Trim();
        return v.Contains('!')
               && !v.Contains('\\')
               && !v.Contains('/')
               && !v.Contains(':');
    }
}
