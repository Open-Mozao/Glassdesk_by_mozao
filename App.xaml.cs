using System.Threading;
using System.Windows;
using GlassDesk.Models;
using GlassDesk.Services;

namespace GlassDesk;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\GlassDesk.SingleInstance";

    private Mutex? _instanceMutex;
    private SettingsPersistence? _persistence;

    /// <summary>阶段 3 起 DockWindow 是桌面常驻宿主，设置中心只是编辑入口。</summary>
    internal static DockWindow? Dock { get; private set; }

    internal static MainWindow? SettingsWindow { get; private set; }

    internal bool IsShuttingDown { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            // 已经有实例在跑（Dock 常驻），这次启动直接退出
            Shutdown();
            return;
        }

        base.OnStartup(e);

        // Dock 常驻 + 设置中心可关，必须显式控制进程生命周期
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        ThemeService.Initialize();
        ThemeService.ApplyTo(this);

        _ = StartupAsync();
    }

    /// <summary>
    /// 启动恢复顺序（阶段 5 硬约束）：
    /// 读配置 → 建主 DockWindow → 恢复位置并完成桌面层挂载 → 建独立托盘窗口并对齐 → 补图标 → 首次布局。
    /// </summary>
    private async Task StartupAsync()
    {
        var store = new SettingsStore();
        var document = store.Load();

        var workspace = WorkspaceLoader.Create(document);

        _persistence = new SettingsPersistence(store, workspace);

        // 首次启动或旧结构迁移：立即写新结构；已有新配置不覆盖。
        if (document is null || document.IsLegacy)
        {
            _persistence.SaveAll();
            if (document?.IsLegacy == true)
                AppLog.Info("旧配置已迁移为新结构，迁移前备份=" + (store.LastMigrationBackupPath ?? "失败"));
        }

        if (document is null)
            AppLog.Info("本次以默认配置启动（首次运行或配置损坏）");

        // 开机启动：配置里是开的就把注册表值按当前 exe 路径重写一遍（适配换目录/重新发布）
        if (workspace.Global.IsAutoStartEnabled)
            AutoStartService.SetEnabled(true);

        var settingsWindow = new MainWindow(workspace);
        var dockWindow = new DockWindow(workspace);

        Dock = dockWindow;
        SettingsWindow = settingsWindow;
        MainWindow = settingsWindow;

        dockWindow.MountSummaryChanged += settingsWindow.UpdateDockStatus;

        dockWindow.Show();

        // 1) 主窗口就位 → 恢复位置 → 抹平桌面层挂载
        // 2) 托盘窗口创建 + 定位 + Z 序
        // 3) 首次布局（内部顺序已固定）
        await dockWindow.StartAsync();

        settingsWindow.UpdateDockStatus(dockWindow.MountSummary);

        // 图标位图异步补取（128×128），补完的图标各自触发反光预计算
        _ = HydrateIconsAsync(workspace, dockWindow);

        settingsWindow.Show();

        // 布局/位置恢复会触发设置变化；启动完成后统一回到“已保存”，
        // 后续只有用户实际编辑才进入“有未保存修改”。
        workspace.MarkAllClean();
    }

    private static async Task HydrateIconsAsync(Workspace workspace, DockWindow dockWindow)
    {
        var shell = new ShellIconService();

        try
        {
            await WorkspaceLoader.HydrateIconsAsync(workspace, shell);
        }
        finally
        {
            shell.Dispose();
        }

        // 图标数量/尺寸可能因恢复而变化，补完再重排一次
        dockWindow.RefreshIconsAfterHydration();
        AppLog.Info("图标补取完成，已重排 Dock");
    }

    /// <summary>设置中心保存当前分组；不传则保存全部（迁移/退出兜底）。</summary>
    internal void SaveSettingsNow(Collection? current = null)
    {
        if (current is not null)
            _persistence?.SaveCurrent(current);
        else
            _persistence?.SaveAll();
    }

    internal void RequestShutdown()
    {
        IsShuttingDown = true;
        _persistence?.Flush();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 强制兜底：无论从哪条路径退出，都再写一次最终状态
        _persistence?.Flush();

        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        _instanceMutex = null;
        base.OnExit(e);
    }
}
