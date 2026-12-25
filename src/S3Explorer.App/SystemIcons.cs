using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace S3Explorer.App;

/// <summary>The icon Windows shows for a file type. Elsewhere, or if Windows has none, the app's own icons.</summary>
internal static class SystemIcons
{
    private static readonly Dictionary<string, IImage> Cache = [];

    public static IImage For(string name, bool folder)
    {
        var extension = folder ? "/" : Path.GetExtension(name).ToLowerInvariant();
        // Programs and shortcuts have icons of their own, which cannot be known without the file.
        if (extension.Length > 20 || extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 && !folder) extension = "";
        if (Cache.TryGetValue(extension, out var image)) return image;
        return Cache[extension] = (OperatingSystem.IsWindows() ? Load(folder ? "folder" : "file" + extension, folder) : null) ?? Icons.Get(folder ? "folder" : "page");
    }

    private const int Size = 32;

    private static Bitmap? Load(string name, bool folder)
    {
        var info = new FileInfoW();
        // USEFILEATTRIBUTES: Windows looks only at the name, so the file does not have to exist.
        if (SHGetFileInfoW(name, folder ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf<FileInfoW>(), 0x100 | 0x10) == 0 || info.Icon == 0) return null;
        var dc = CreateCompatibleDC(0);
        nint section = 0, old = 0;
        try
        {
            var header = new BitmapHeader { Size = 40, Width = Size, Height = -Size, Planes = 1, BitCount = 32 };
            section = CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
            if (section == 0) return null;
            old = SelectObject(dc, section);
            if (!DrawIconEx(dc, 0, 0, info.Icon, Size, Size, 0, 0, 3)) return null;
            GdiFlush();
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, bits, new PixelSize(Size, Size), new Vector(96, 96), Size * 4);
        }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (section != 0) DeleteObject(section);
            DeleteDC(dc);
            DestroyIcon(info.Icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoW
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPerMeter, YPerMeter, Used, Important;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfoW(string path, uint attributes, ref FileInfoW info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
