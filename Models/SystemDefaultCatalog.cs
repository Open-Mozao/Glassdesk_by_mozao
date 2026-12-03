using System.Collections.Generic;

namespace GlassDesk.Models;

/// <summary>
/// 首次启动/手动重置时的系统自带应用默认分组。
/// 只保存系统命令或 shell 命名空间，不写死任何用户本机路径。
/// </summary>
internal static class SystemDefaultCatalog
{
    public const string CollectionName = "系统应用";

    public static IReadOnlyList<AppItem> CreateItems()
    {
        return
        [
            ShellFolder("此电脑", "shell:MyComputerFolder", "shell:MyComputerFolder"),
            ShellFolder("回收站", "shell:RecycleBinFolder", "shell:RecycleBinFolder"),
            ShellFolder("控制面板", "shell:ControlPanelFolder", "shell:ControlPanelFolder"),
            SystemExe("记事本", "notepad.exe"),
            SystemExe("计算器", "calc.exe", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            SystemExe("画图", "mspaint.exe"),
            SystemExe("截图工具", "snippingtool.exe", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App"),
            ShellFolder("设置", "shell:ms-settings:", "ms-settings:")
        ];
    }

    private static AppItem ShellFolder(string displayName, string sourcePath, string arguments)
    {
        var item = new AppItem(sourcePath);
        item.DisplayName = displayName;
        item.TargetPath = "explorer.exe";     // 运行时由系统 PATH 解析，不写绝对路径
        item.Arguments = arguments;
        item.LaunchKind = AppLaunchKind.ShellFolder;
        item.IsSystemDefault = true;
        return item;
    }

    private static AppItem SystemExe(string displayName, string command, string? fallbackAumid = null)
    {
        var item = new AppItem(command);
        item.DisplayName = displayName;
        item.LaunchKind = AppLaunchKind.SystemExe;
        item.AppUserModelId = fallbackAumid;
        item.IsSystemDefault = true;
        return item;
    }
}
