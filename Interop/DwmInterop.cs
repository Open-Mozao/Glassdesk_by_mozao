using System.Runtime.InteropServices;

namespace GlassDesk.Interop;

/// <summary>DWM 合成层属性写入封装：只保留深色标题栏，不再设置系统背景材质。</summary>
internal static class DwmInterop
{
    /// <summary>DWMWA_USE_IMMERSIVE_DARK_MODE，让非客户区跟随深色/浅色主题。</summary>
    public const int AttributeUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>写入 32 位整型属性，返回 HRESULT（0 = S_OK）。</summary>
    public static int SetInt32(IntPtr hwnd, int attribute, int value)
        => DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
}
