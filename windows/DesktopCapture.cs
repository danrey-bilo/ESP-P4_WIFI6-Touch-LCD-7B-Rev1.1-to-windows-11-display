using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace P4Display;

// A top-down DIB and its device context live for the capture session. GDI
// writes directly to the bitmap used by the dirty checker and JPEG encoder.
internal sealed class DesktopCapture : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo { public int Size, Flags; public nint Handle; public Point Position; }
    [StructLayout(LayoutKind.Sequential)]
    struct IconInfo { public int IsIcon, X, Y; public nint Mask, Color; }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] static extern bool GetIconInfo(nint icon, out IconInfo info);
    [DllImport("user32.dll")] static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int w, int h, int index, nint brush, int flags);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint handle);
    [StructLayout(LayoutKind.Sequential, Size = 44)]
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public ushort Planes, Depth;
    }

    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint source);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint bitmap);
    [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] static extern bool BitBlt(nint dest, int dx, int dy, int w, int h, nint src, int x, int y, uint op);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();

    nint memory, dib, original;
    internal Bitmap Image { get; }

    internal DesktopCapture()
    {
        var info = new BitmapInfo { Size = 40, Width = Wire.Width, Height = -Wire.Height, Planes = 1, Depth = 32 };
        try
        {
            memory = CreateCompatibleDC(0);
            dib = CreateDIBSection(memory, ref info, 0, out var pixels, 0, 0);
            if (memory == 0 || dib == 0 || pixels == 0 || (original = SelectObject(memory, dib)) == 0)
                throw new InvalidOperationException("Could not allocate the screen buffer.");
            Image = new Bitmap(Wire.Width, Wire.Height, Wire.Width * 4, PixelFormat.Format32bppRgb, pixels);
        }
        catch { ReleaseBuffers(); throw; }
    }

    internal bool Grab(Target target)
    {
        if (!target.IsCurrent()) return false;
        var source = GetDC(0);
        if (source == 0) return false;
        try
        {
            if (!BitBlt(memory, 0, 0, Wire.Width, Wire.Height, source, target.Bounds.X, target.Bounds.Y, 0xcc0020))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { ReleaseDC(0, source); }
        var c = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (GetCursorInfo(ref c) && (c.Flags & 1) != 0 && target.Bounds.Contains(c.Position) &&
            GetIconInfo(c.Handle, out var icon))
        {
            try
            {
                DrawIconEx(memory, c.Position.X - target.Bounds.X - icon.X, c.Position.Y - target.Bounds.Y - icon.Y,
                           c.Handle, 0, 0, 0, 0, 3);
            }
            finally
            {
                if (icon.Mask != 0) DeleteObject(icon.Mask);
                if (icon.Color != 0) DeleteObject(icon.Color);
            }
        }
        GdiFlush();
        return target.IsCurrent();
    }

    void ReleaseBuffers()
    {
        if (original != 0) SelectObject(memory, original);
        if (dib != 0) DeleteObject(dib);
        if (memory != 0) DeleteDC(memory);
        original = dib = memory = 0;
    }

    public void Dispose()
    {
        Image.Dispose();
        ReleaseBuffers();
    }
}
