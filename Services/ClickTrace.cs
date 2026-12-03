using System.IO;
using System.Text;

namespace GlassDesk.Services;

/// <summary>
/// 点击链路专用追踪日志（阶段 9）：%AppData%\GlassDesk\click-trace.log。
/// 默认开启；在 %AppData%\GlassDesk\ 放一个 no-click-trace.flag 即可关闭（下次启动生效）。
/// 只写文件、不画任何屏幕元素，日志失败绝不影响点击链路。
/// </summary>
internal static class ClickTrace
{
    private const long MaxBytes = 512 * 1024;

    private static readonly object Gate = new();

    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GlassDesk");

    private static readonly string FilePath = Path.Combine(DirectoryPath, "click-trace.log");

    private static readonly bool Disabled = File.Exists(Path.Combine(DirectoryPath, "no-click-trace.flag"));

    public static bool Enabled => !Disabled;

    public static void Log(string message)
    {
        if (Disabled)
            return;

        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);

                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);

                var line = $"{DateTime.Now:HH:mm:ss.fff} | {message}{Environment.NewLine}";
                File.AppendAllText(FilePath, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 追踪日志不允许影响点击
        }
    }
}
