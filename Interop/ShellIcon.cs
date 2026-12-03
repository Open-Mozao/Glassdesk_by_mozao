using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassDesk.Interop;

/// <summary>
/// 取文件关联图标，只走 Win11 的 IShellItemImageFactory（一次拿到指定尺寸的位图），
/// 因此不存在“先读原图再缩放”的同步大图解码路径。
/// </summary>
internal static class ShellIcon
{
    private const uint SiigbfBiggerSizeOk = 0x00000001;
    private const uint SiigbfIconOnly = 0x00000004;

    /// <summary>在后台线程调用；返回已 Freeze 的位图，失败返回 null。</summary>
    public static ImageSource? Extract(string path, int pixelSize)
    {
        IShellItemImageFactory? factory = null;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            if (factory is null)
                return null;

            var size = new SizeStruct(pixelSize, pixelSize);
            var hr = factory.GetImage(size, SiigbfIconOnly | SiigbfBiggerSizeOk, out var hbitmap);
            if (hr != 0 || hbitmap == IntPtr.Zero)
                return null;

            try
            {
                return HBitmapToBitmapSource(hbitmap);
            }
            finally
            {
                DeleteObject(hbitmap);
            }
        }
        catch (COMException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
        finally
        {
            if (factory is not null)
                Marshal.ReleaseComObject(factory);
        }
    }

    private static BitmapSource? HBitmapToBitmapSource(IntPtr hbitmap)
    {
        var source = new Bitmap32();
        if (GetObject(hbitmap, Marshal.SizeOf<Bitmap32>(), ref source) == 0 || source.Width <= 0 || source.Height == 0)
            return null;

        var width = source.Width;
        var height = Math.Abs(source.Height);

        var info = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                Height = -height, // 负值 = 自上而下
                Planes = 1,
                BitCount = 32,
                Compression = 0 // BI_RGB
            }
        };

        var pixels = new byte[width * height * 4];
        var hdc = CreateCompatibleDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
            return null;

        try
        {
            if (GetDIBits(hdc, hbitmap, 0, (uint)height, pixels, ref info, 0) == 0)
                return null;
        }
        finally
        {
            DeleteDC(hdc);
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SizeStruct size, uint flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SizeStruct
    {
        private readonly int _cx;
        private readonly int _cy;

        public SizeStruct(int cx, int cy)
        {
            _cx = cx;
            _cy = cy;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap32
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public short Planes;
        public short BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr bindingContext,
        [In] ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr hObject, int count, ref Bitmap32 target);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbitmap,
        uint startScan,
        uint scanLines,
        [Out] byte[] bits,
        ref BitmapInfo info,
        uint usage);
}
