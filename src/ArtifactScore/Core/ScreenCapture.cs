using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ArtifactScore.Native;

namespace ArtifactScore.Core;

public static class ScreenCapture
{
    /// <summary>Captures a physical-pixel rectangle from the desktop.</summary>
    public static Bitmap Capture(Rectangle rect, bool includeLayeredWindows = false)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
            throw new ArgumentException("截图区域为空", nameof(rect));

        var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        IntPtr destination = g.GetHdc();
        IntPtr screen = NativeMethods.GetDC(IntPtr.Zero);
        bool ok;
        try
        {
            uint rop = NativeMethods.SRCCOPY | (includeLayeredWindows ? NativeMethods.CAPTUREBLT : 0);
            ok = NativeMethods.BitBlt(destination, 0, 0, rect.Width, rect.Height, screen, rect.X, rect.Y, rop);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, "BitBlt 截图失败 (Win32 " + err + ")");
            }
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screen);
            g.ReleaseHdc(destination);
        }
        return bitmap;
    }

    /// <summary>
    /// Returns true when the frame is essentially black. This is the typical
    /// symptom of GDI capture against true exclusive fullscreen or a protected
    /// presentation path, and lets the UI show a useful hint instead of
    /// silently claiming no artifact panel was found.
    /// </summary>
    public static bool IsMostlyBlack(Bitmap bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height;
        if (w == 0 || h == 0) return true;
        int stepX = Math.Max(1, w / 42);
        int stepY = Math.Max(1, h / 42);
        int total = 0, dark = 0;
        for (int y = 0; y < h; y += stepY)
        {
            for (int x = 0; x < w; x += stepX)
            {
                var c = bitmap.GetPixel(x, y);
                total++;
                if (c.R < 12 && c.G < 12 && c.B < 12) dark++;
            }
        }
        return total > 0 && dark >= total * 0.88;
    }

    /// <summary>BitBlt leaves the alpha channel at zero; make PNG screenshots opaque.</summary>
    public static void MakeOpaque(Bitmap bitmap)
    {
        if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
            throw new ArgumentException("MakeOpaque 需要 32bppArgb 位图");
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            byte[] row = new byte[bitmap.Width * 4];
            for (int y = 0; y < bitmap.Height; y++)
            {
                IntPtr rowPtr = data.Scan0 + y * data.Stride;
                Marshal.Copy(rowPtr, row, 0, row.Length);
                for (int i = 3; i < row.Length; i += 4) row[i] = 255;
                Marshal.Copy(row, 0, rowPtr, row.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
