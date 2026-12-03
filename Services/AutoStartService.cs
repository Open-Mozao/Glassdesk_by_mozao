using Microsoft.Win32;
using System.IO;

namespace GlassDesk.Services;

/// <summary>
/// 开机启动：HKCU\Software\Microsoft\Windows\CurrentVersion\Run。
/// 值名固定 GlassDesk，指向当前进程 exe（单文件发布时就是那一个 exe 的绝对路径）。
/// 默认不写入；关闭时删掉值。写注册表失败只记日志，不影响主流程。
/// </summary>
public static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GlassDesk";

    /// <summary>当前应该写入命令行的可执行文件路径。</summary>
    public static string ExecutablePath
    {
        get
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                return path;

            // 兜底：单文件发布时 ProcessPath 就是 exe；否则用启动程序集位置
            var assembly = Environment.GetCommandLineArgs()[0];
            return Path.GetFullPath(assembly);
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(ValueName) as string;
            if (string.IsNullOrEmpty(value)) return false;

            // 路径被移动过（换目录/重新发布）视为未启用，下次开启会重写
            return string.Equals(value.Trim('"'), ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"读取开机启动失败：{ex.Message}");
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath);

            if (key is null)
                return false;

            if (enabled)
                key.SetValue(ValueName, $"\"{ExecutablePath}\"", RegistryValueKind.String);
            else if (key.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);

            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"写入开机启动失败：{ex.Message}");
            return false;
        }
    }
}
