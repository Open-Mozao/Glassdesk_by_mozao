using System.IO;

namespace GlassDesk.Services;

/// <summary>
/// 诊断开关（正常运行时全部关闭）。
/// 支持两种开法：环境变量 `GLASSDESK_FPS=1` / `GLASSDESK_DEBUG_LAYERS=1`，
/// 或者放一个标记文件（从资源管理器/脚本启动时环境变量不一定继承得到）。
/// </summary>
internal static class DebugFlags
{
    private static readonly string FlagDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassDesk");

    public static bool Fps => Read("GLASSDESK_FPS", "fps.flag");

    /// <summary>白条逐层排查：托盘高光染红、托盘窗口染绿、反光层染蓝。</summary>
    public static bool Layers => Read("GLASSDESK_DEBUG_LAYERS", "debug-layers.flag");

    private static bool Read(string variable, string flagFile)
    {
        if (Environment.GetEnvironmentVariable(variable) == "1")
            return true;

        try
        {
            return File.Exists(Path.Combine(FlagDirectory, flagFile));
        }
        catch
        {
            return false;
        }
    }
}
