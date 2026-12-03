using System.IO;
using System.Text;
using GlassDesk.Models;

namespace GlassDesk.Services;

/// <summary>
/// 启动专用日志：%AppData%\GlassDesk\launch.log。
/// 和 AppLog(log.txt) 分开：启动链路的问题只看这一个文件即可，
/// 每条记录包含 时间 / 应用名 / 启动类型 / 源路径 / 目标 / AUMID / 参数 / 结果 / 异常。
/// 日志失败绝不影响启动本身。
/// </summary>
internal static class LaunchLog
{
    private const long MaxBytes = 512 * 1024;

    private static readonly object Gate = new();

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDesk", "launch.log");

    public static void Record(
        AppItem item,
        AppLaunchKind kind,
        string? resolvedPath,
        LaunchResult result,
        Exception? exception = null)
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);

                var line = string.Join(" | ",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                    $"app=\"{item.DisplayName}\"",
                    $"kind={kind}",
                    $"source=\"{item.SourcePath}\"",
                    $"target=\"{item.TargetPath ?? "-"}\"",
                    $"aumid=\"{item.AppUserModelId ?? "-"}\"",
                    $"args=\"{item.Arguments ?? "-"}\"",
                    $"resolved=\"{resolvedPath ?? "-"}\"",
                    $"result={result.Status}",
                    $"detail=\"{Escape(result.Message)}\"",
                    $"exception={(exception is null ? "-" : $"{exception.GetType().Name}: {Escape(exception.Message)}")}",
                    $"hresult={(exception is null ? "-" : $"0x{exception.HResult:X8}")}");

                File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 日志不允许影响启动
        }
    }

    private static string Escape(string value)
        => value.Replace("\r", " ").Replace("\n", " ").Replace("\"", "'");
}
