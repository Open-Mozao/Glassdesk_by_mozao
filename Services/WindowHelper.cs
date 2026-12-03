using System.Runtime.InteropServices;
using System.Windows;

namespace GlassDesk.Services;

/// <summary>
/// 把已运行应用的窗口带回前台。
/// 只做“还原 + 切前台”，不改目标窗口的 Topmost/样式，避免污染别人的窗口。
/// </summary>
internal static class WindowHelper
{
    private const int SwRestore = 9;
    private const int SwShow = 5;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    public readonly record struct ActivationResult(bool Success, bool Restored, string Detail);

    /// <summary>在 UI 线程执行：AttachThreadInput 需要当前线程有输入队列，后台线程执行容易被前台锁拒绝。</summary>
    public static ActivationResult Activate(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero)
            return new ActivationResult(false, false, "窗口句柄为空");

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => ActivateCore(hWnd));

        return ActivateCore(hWnd);
    }

    private static ActivationResult ActivateCore(IntPtr hWnd)
    {
        var restored = false;

        try
        {
            if (IsIconic(hWnd))
            {
                ShowWindow(hWnd, SwRestore);
                restored = true;
            }
            else if (!IsWindowVisible(hWnd))
            {
                ShowWindow(hWnd, SwShow);
                restored = true;
            }

            var foreground = SetForegroundWindow(hWnd);
            if (foreground || GetForegroundWindow() == hWnd)
                return new ActivationResult(true, restored, restored ? "窗口已还原并切到前台" : "窗口已切到前台");

            // 前台锁兜底：临时把当前 UI 线程的输入队列附到目标窗口线程，再切一次，随后立即分离。
            uint targetThread = GetWindowThreadProcessId(hWnd, out _);
            var currentThread = GetCurrentThreadId();
            var attached = targetThread != 0
                           && targetThread != currentThread
                           && AttachThreadInput(currentThread, targetThread, true);

            if (attached)
            {
                try
                {
                    BringWindowToTop(hWnd);
                    foreground = SetForegroundWindow(hWnd);
                }
                finally
                {
                    AttachThreadInput(currentThread, targetThread, false);
                }
            }

            if (foreground || GetForegroundWindow() == hWnd)
                return new ActivationResult(true, restored, restored ? "窗口已还原并切到前台" : "窗口已切到前台");

            return new ActivationResult(false, restored,
                "已找到运行中的窗口，但系统拒绝了前台切换（SetForegroundWindow returned false）");
        }
        catch (Exception ex)
        {
            return new ActivationResult(false, restored, $"窗口激活异常：{ex.Message}");
        }
    }
}
