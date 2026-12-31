using System.Runtime.InteropServices;

namespace NetQosManager;

/// <summary>
/// Tells whether a window is completely hidden behind other windows, or on another virtual desktop. Windows doesn't
/// report this to apps, so it walks the windows above and subtracts each one that is certain to hide what's below.
/// When in doubt the window counts as visible.
/// </summary>
internal static unsafe class WindowCover
{
    private const uint GW_HWNDPREV = 3; // the next window up
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;
    private const uint LWA_COLORKEY = 1, LWA_ALPHA = 2;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
    private const int RGN_DIFF = 4, NULLREGION = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowRgnBox(IntPtr hWnd, out RECT rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, void* value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool SetRectRgn(IntPtr rgn, int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);

    public static bool IsHidden(IntPtr window)
    {
        if (IsCloaked(window)) return true;
        if (!TryGetBounds(window, out var r)) return false;

        IntPtr remaining = CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom), other = CreateRectRgn(0, 0, 0, 0);
        try
        {
            IntPtr above = window;
            for (int i = 0; i < 2000 && (above = GetWindow(above, GW_HWNDPREV)) != IntPtr.Zero; i++)
            {
                if (!HidesWhatIsBelow(above) || !TryGetBounds(above, out var o)) continue;
                SetRectRgn(other, o.Left, o.Top, o.Right, o.Bottom);
                if (CombineRgn(remaining, remaining, other, RGN_DIFF) == NULLREGION) return true;
            }
            return false;
        }
        finally
        {
            DeleteObject(remaining);
            DeleteObject(other);
        }
    }

    private static bool HidesWhatIsBelow(IntPtr h)
    {
        if (!IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return false;
        long style = GetWindowLongPtr(h, GWL_EXSTYLE);
        if ((style & WS_EX_TRANSPARENT) != 0) return false; // click-through overlay
        if ((style & WS_EX_LAYERED) != 0 &&
            !(GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & LWA_COLORKEY) == 0 && (flags & LWA_ALPHA) != 0 && alpha == 255))
            return false; // possibly see-through
        return GetWindowRgnBox(h, out _) == 0; // otherwise not a plain rectangle
    }

    /// <summary>Cloaked windows count as visible to Windows but aren't on screen, such as those on another virtual desktop.</summary>
    private static bool IsCloaked(IntPtr h)
    {
        int cloaked = 0;
        return DwmGetWindowAttribute(h, DWMWA_CLOAKED, &cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    /// <summary>The visible frame without its shadow, always in real pixels whatever each window's DPI setting.</summary>
    private static bool TryGetBounds(IntPtr h, out RECT r)
    {
        fixed (RECT* p = &r) return DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, p, sizeof(RECT)) == 0;
    }
}
