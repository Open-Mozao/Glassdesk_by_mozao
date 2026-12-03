using System.IO;

namespace GlassDesk.Services;

/// <summary>
/// 系统自带命令解析：默认分组只存 notepad / calc 这类命令名，每次启动按当前机器的 PATH 重新解析。
/// 这样配置文件不会绑死某台电脑的 C:\Windows\System32 路径。
/// </summary>
internal static class SystemExecutableResolver
{
    private static readonly string[] Extensions = [".exe", ".com", ".bat", ".cmd"];

    public static string? Resolve(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        var trimmed = command.Trim().Trim('"');
        if (trimmed.Length == 0)
            return null;

        // 已经是有效绝对/相对文件路径
        if (File.Exists(trimmed))
            return Path.GetFullPath(trimmed);

        // 带目录但文件不存在：不再把它当命令名拼 PATH，避免奇怪的结果
        if (trimmed.Contains('\\') || trimmed.Contains('/'))
            return null;

        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue))
            return null;

        var hasExtension = Extensions.Any(ext => trimmed.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
        var candidates = hasExtension ? new[] { trimmed } : Extensions.Select(ext => trimmed + ext).ToArray();

        foreach (var rawDir in pathValue.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            if (dir.Length == 0)
                continue;

            foreach (var candidate in candidates)
            {
                var full = Path.Combine(dir, candidate);
                if (File.Exists(full))
                    return full;
            }
        }

        return null;
    }
}
