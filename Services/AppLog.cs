using System.IO;
using System.Text;

namespace GlassDesk.Services;

/// <summary>
/// 极简日志：%AppData%\GlassDesk\log.txt，只在启动/恢复/降级等关键节点写，
/// 超过 512KB 就滚成 log.old.txt，不参与任何高频路径。
/// </summary>
public static class AppLog
{
    private const long MaxBytes = 512 * 1024;

    private static readonly object Gate = new();

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDesk", "log.txt");

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : $"{message}: {ex.GetType().Name} {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var path = FilePath;
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                    File.Move(path, path + ".old", overwrite: true);

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 日志不允许影响主流程
        }
    }
}
