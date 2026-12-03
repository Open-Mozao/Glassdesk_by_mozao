using System.Runtime.InteropServices;

namespace GlassDesk.Interop;

/// <summary>
/// 用 RtlGetVersion 读取真实系统 Build 号。
/// Environment.OSVersion 在缺少清单/兼容声明时会被“兼容层”伪装，不能作为判定依据。
/// </summary>
internal static class OsInfo
{
    private static int? _buildNumber;

    public static int BuildNumber => _buildNumber ??= ReadBuildNumber();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OsVersionInfoExW
    {
        public int Size;
        public int MajorVersion;
        public int MinorVersion;
        public int BuildNumber;
        public int PlatformId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string CsdVersion;

        public short ServicePackMajor;
        public short ServicePackMinor;
        public short SuiteMask;
        public byte ProductType;
        public byte Reserved;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int RtlGetVersion(ref OsVersionInfoExW versionInfo);

    private static int ReadBuildNumber()
    {
        var info = new OsVersionInfoExW
        {
            Size = Marshal.SizeOf<OsVersionInfoExW>(),
            CsdVersion = string.Empty
        };

        if (RtlGetVersion(ref info) == 0 && info.BuildNumber > 0)
            return info.BuildNumber;

        return Environment.OSVersion.Version.Build;
    }
}
