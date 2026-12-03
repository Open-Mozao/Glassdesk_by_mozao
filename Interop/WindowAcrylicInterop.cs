using System;
using System.Runtime.InteropServices;

namespace GlassDesk.Interop;

public enum GlassBackend
{
    Simulated,
    Acrylic,
    Mica
}

/// <summary>
/// 仅给设置中心 MainWindow 使用的窗口背景。
/// 先尝试 Win10/11 的 SetWindowCompositionAttribute Acrylic；
/// 失败再尝试 Win11 的 DWM SystemBackdropType（Acrylic/Mica）。
/// Dock / 托盘窗口不调用这里，避免桌面层窗口再走 Acrylic 的不稳定路径。
/// </summary>
internal static class WindowAcrylicInterop
{
    private const int WcaAccentPolicy = 19;
    private const int AccentEnableAcrylicBlurBehind = 4;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpRound = 2;
    private const int DwmsbtMainWindow = 2;
    private const int DwmsbtTransientWindow = 3;

    private static readonly int AccentPolicySize = Marshal.SizeOf<AccentPolicy>();

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;   // ABGR
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowCompositionAttribute(
        IntPtr hwnd,
        ref WindowCompositionAttributeData data);

    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int valueSize);

    /// <summary>
    /// 返回实际启用的背景类型；调用方用 Simulated 时铺半透明底色，不要静默变灰。
    /// </summary>
    public static GlassBackend Apply(IntPtr hwnd, bool lightTheme)
    {
        if (hwnd == IntPtr.Zero)
            return GlassBackend.Simulated;

        if (DwmIsCompositionEnabled(out var compositionEnabled) != 0 || !compositionEnabled)
            return GlassBackend.Simulated;

        TrySetRoundCorner(hwnd);

        if (TrySetAcrylic(hwnd, lightTheme))
            return GlassBackend.Acrylic;

        if (TrySetDwmBackdrop(hwnd))
            return GlassBackend.Mica;

        return GlassBackend.Simulated;
    }

    private static bool TrySetAcrylic(IntPtr hwnd, bool lightTheme)
    {
        if (Environment.OSVersion.Version.Build < 17763)
            return false;

        try
        {
            // 深色：0x11151B；浅色：0xF3F5F9。alpha 0x66，落在任务要求的 0x40–0x80 内。
            var tint = lightTheme ? 0xF3F5F9u : 0x11151Bu;
            const uint alpha = 0x66;

            var gradient = (alpha << 24)
                           | ((tint & 0xFF) << 16)             // R
                           | (((tint >> 8) & 0xFF) << 8)       // G
                           | ((tint >> 16) & 0xFF);             // B

            var policy = new AccentPolicy
            {
                AccentState = AccentEnableAcrylicBlurBehind,
                AccentFlags = 2,
                GradientColor = gradient,
                AnimationId = 0
            };

            var size = AccentPolicySize;
            var pointer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, pointer, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WcaAccentPolicy,
                    Data = pointer,
                    SizeOfData = size
                };

                return SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Win11 22H2+ 的系统背景材质。TransientWindow 是任务要求里更接近 Acrylic 的一档；
    /// 失败再试 Mica。Win10 上 DwmSetWindowAttribute 返回非 0，自动跳过。
    /// </summary>
    private static bool TrySetDwmBackdrop(IntPtr hwnd)
    {
        try
        {
            var backdrop = DwmsbtTransientWindow;
            if (DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int)) == 0)
                return true;

            backdrop = DwmsbtMainWindow;
            return DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int)) == 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    private static void TrySetRoundCorner(IntPtr hwnd)
    {
        try
        {
            var preference = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch (EntryPointNotFoundException)
        {
            // Win10 不支持，保持矩形窗口即可
        }
        catch (DllNotFoundException)
        {
            // 同上
        }
    }
}
