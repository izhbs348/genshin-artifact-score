using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ArtifactScore.Native;

namespace ArtifactScore.Core;

/// <summary>
/// Native, per-pixel-alpha, click-through, no-activate, topmost overlay window.
/// It uses UpdateLayeredWindow with a 32bpp DIB and is deliberately not a
/// WinForms control, avoiding any focus stealing from the game.
/// </summary>
public sealed class LayeredOverlayWindow : IDisposable
{
    private IntPtr _hwnd;
    private bool _visible;
    private bool _disposed;
    private bool _captureExcluded;

    public bool IsVisible => _visible;
    public Rectangle Bounds { get; private set; }
    public IntPtr Handle => _hwnd;

    public void Update(Bitmap bitmap, Point location)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureWindow();

        int width = bitmap.Width;
        int height = bitmap.Height;
        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr dib = IntPtr.Zero;
        IntPtr oldObject = IntPtr.Zero;
        try
        {
            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) throw new Win32Exception("GetDC 失败");
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) throw new Win32Exception("CreateCompatibleDC 失败");

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0, // BI_RGB
                    biSizeImage = (uint)(width * height * 4),
                },
            };
            dib = NativeMethods.CreateDIBSection(memDc, ref bmi, NativeMethods.DIB_RGB_COLORS,
                out IntPtr bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDIBSection 失败");
            oldObject = NativeMethods.SelectObject(memDc, dib);

            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                byte[] row = new byte[width * 4];
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    Marshal.Copy(row, 0, bits + y * width * 4, row.Length);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            var destination = new NativeMethods.POINT(location.X, location.Y);
            var size = new NativeMethods.SIZE(width, height);
            var source = new NativeMethods.POINT(0, 0);
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA,
            };
            bool ok = NativeMethods.UpdateLayeredWindow(
                _hwnd, screenDc, ref destination, ref size, memDc, ref source, 0, ref blend, (int)NativeMethods.ULW_ALPHA);
            if (!ok)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateLayeredWindow 失败");
        }
        finally
        {
            if (oldObject != IntPtr.Zero && memDc != IntPtr.Zero) NativeMethods.SelectObject(memDc, oldObject);
            if (dib != IntPtr.Zero) NativeMethods.DeleteObject(dib);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }

        // ShowWithoutActivation + topmost reassertion. The game itself is topmost,
        // so this is repeated on a timer while the badge is on screen.
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOOWNERZORDER | NativeMethods.SWP_SHOWWINDOW);
        _visible = true;
        Bounds = new Rectangle(location.X, location.Y, width, height);
    }

    public void Hide()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        if (_visible)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
            _visible = false;
        }
    }

    public void ReassertTopMost()
    {
        if (_disposed || _hwnd == IntPtr.Zero || !_visible) return;
        NativeMethods.SetWindowPos(_hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOOWNERZORDER | NativeMethods.SWP_SHOWWINDOW);
    }

    private void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero && NativeMethods.IsWindow(_hwnd)) return;
        int exStyle = NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT |
                      NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE |
                      NativeMethods.WS_EX_TOPMOST;
        _hwnd = NativeMethods.CreateWindowEx(
            exStyle, "STATIC", "GenshinArtifactScoreOverlay", NativeMethods.WS_POPUP,
            0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "创建透明悬浮窗失败");
        // Windows 10 2004+: exclude this window from screen capture. Without
        // it, GDI screen snapshots can still contain our own badge on some
        // systems; OCR then reads the badge, shifts/re-sizes it, and the next
        // frame reads the moved badge — a visible feedback loop ("乱跳").
        try
        {
            _captureExcluded = NativeMethods.SetWindowDisplayAffinity(_hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
        }
        catch
        {
            _captureExcluded = false;
        }
        AppLog.Info(_captureExcluded
            ? "悬浮层防自捕获：WDA_EXCLUDEFROMCAPTURE 已启用"
            : "悬浮层防自捕获：系统未接受 WDA_EXCLUDEFROMCAPTURE，将依赖稳定性过滤");
    }

    /// <summary>True when the OS accepted WDA_EXCLUDEFROMCAPTURE.</summary>
    public bool CaptureExcluded => _captureExcluded;

    /// <summary>
    /// Temporarily include/exclude the badge from capture. Used only by the
    /// explicit demo screenshot (which intentionally wants the badge baked in).
    /// </summary>
    public void SetCaptureExclusion(bool exclude)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        try
        {
            _captureExcluded = NativeMethods.SetWindowDisplayAffinity(_hwnd,
                exclude ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE);
        }
        catch
        {
            // Keep previous state; a failed toggle only affects the demo PNG.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        _visible = false;
    }
}
