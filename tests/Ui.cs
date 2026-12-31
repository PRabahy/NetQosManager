using System.Reflection;
using System.Runtime.InteropServices;

namespace NetQosManager.Tests;

/// <summary>Drives windows without getting in the way of whoever is using the PC.</summary>
internal static class Ui
{
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102;
    private const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;
    private const int LVM_GETNEXTITEM = 0x100C, LVM_GETHEADER = 0x101F, LVM_GETTOPINDEX = 0x1027, LVM_GETCOUNTPERPAGE = 0x1028;
    private const int LVNI_FOCUSED = 1;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WH_CBT = 5, HCBT_ACTIVATE = 5;
    private const int SRCCOPY = 0xCC0020;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hWnd, int msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hWnd, int msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint hWnd, int index, nint value);
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hWnd, nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dest, int x, int y, int w, int h, nint src, int sx, int sy, int rop);

    // ---------------------------------------------------------------- staying out of the way

    private static readonly HookProc RefuseActivation = (code, w, l) => code == HCBT_ACTIVATE ? 1 : CallNextHookEx(0, code, w, l);

    /// <summary>Windows opened by the tests never become the active window.</summary>
    public static void NeverTakeFocus() => SetWindowsHookExW(WH_CBT, RefuseActivation, 0, GetCurrentThreadId());

    /// <summary>Makes a window invisible and click-through. It still paints as usual.</summary>
    public static void Hide(Form form)
    {
        form.Opacity = 0;
        form.ShowInTaskbar = false;
        MakeClickThrough(form);
    }

    public static void MakeClickThrough(Form form) =>
        SetWindowLongPtrW(form.Handle, GWL_EXSTYLE, GetWindowLongPtrW(form.Handle, GWL_EXSTYLE) | WS_EX_TRANSPARENT);

    // ---------------------------------------------------------------- private members

    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    public static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Any)!.GetValue(target)!;

    public static void SetField(object target, string name, object value) => target.GetType().GetField(name, Any)!.SetValue(target, value);

    public static object? Call(object target, string method, params object?[] args) => target.GetType().GetMethod(method, Any)!.Invoke(target, args);

    public static object? CallStatic(Type type, string method, params object?[] args) => type.GetMethod(method, Any)!.Invoke(null, args);

    // ---------------------------------------------------------------- list views

    public static int TopIndex(ListView list) => (int)SendMessageW(list.Handle, LVM_GETTOPINDEX, 0, 0);
    public static int RowsPerPage(ListView list) => (int)SendMessageW(list.Handle, LVM_GETCOUNTPERPAGE, 0, 0);
    public static int FocusedIndex(ListView list) => (int)SendMessageW(list.Handle, LVM_GETNEXTITEM, -1, LVNI_FOCUSED);

    public static void ClickHeader(ListView list, int column)
    {
        int x = list.Columns.Cast<ColumnHeader>().Take(column).Sum(c => c.Width) + 30;
        nint header = SendMessageW(list.Handle, LVM_GETHEADER, 0, 0);
        PostMessageW(header, WM_LBUTTONDOWN, 1, At(x, 8));
        PostMessageW(header, WM_LBUTTONUP, 0, At(x, 8));
    }

    /// <summary>
    /// Selects a row and raises the list's click events. Windows Forms takes the position of a real click from the
    /// mouse pointer, which belongs to the user.
    /// </summary>
    public static void ClickRow(TrafficListView list, int index, int x, bool twice = false)
    {
        list.SelectRow(index);
        Call(list, "OnMouseClick", new MouseEventArgs(MouseButtons.Left, 1, x, list.GetItemRect(index).Top + 8, 0));
        if (twice) Call(list, "OnDoubleClick", EventArgs.Empty);
    }

    public static void RightClickRow(ListView list, int index)
    {
        nint at = At(80, list.GetItemRect(index).Top + 8);
        PostMessageW(list.Handle, WM_RBUTTONDOWN, 2, at);
        PostMessageW(list.Handle, WM_RBUTTONUP, 0, at);
    }

    public static void Press(Control control, Keys key, bool ctrl = false)
    {
        var state = new byte[256];
        GetKeyboardState(state);
        byte before = state[(int)Keys.ControlKey];
        state[(int)Keys.ControlKey] = (byte)(ctrl ? 0x80 : 0);
        SetKeyboardState(state);
        SendMessageW(control.Handle, WM_KEYDOWN, (nint)(int)key, 0);
        SendMessageW(control.Handle, WM_KEYUP, (nint)(int)key, 0);
        state[(int)Keys.ControlKey] = before;
        SetKeyboardState(state);
    }

    public static void Type(Control control, string text)
    {
        foreach (char c in text) SendMessageW(control.Handle, WM_CHAR, c, 0);
    }

    private static nint At(int x, int y) => (y << 16) | (x & 0xFFFF);

    // ---------------------------------------------------------------- pixels

    /// <summary>
    /// Compares what is on screen with a full repaint. Any difference is something a refresh forgot to redraw.
    /// </summary>
    public static int StalePixels(Control control)
    {
        control.Update();
        using var shown = Capture(control);
        control.Refresh();
        using var correct = Capture(control);

        int stale = 0;
        for (int y = 0; y < shown.Height; y += 2)
            for (int x = 0; x < shown.Width; x += 2)
                if (shown.GetPixel(x, y) != correct.GetPixel(x, y)) stale++;
        return stale;
    }

    private static Bitmap Capture(Control control)
    {
        var bitmap = new Bitmap(control.ClientSize.Width, control.ClientSize.Height);
        using var g = Graphics.FromImage(bitmap);
        nint dest = g.GetHdc(), source = GetDC(control.Handle);
        BitBlt(dest, 0, 0, bitmap.Width, bitmap.Height, source, 0, 0, SRCCOPY);
        ReleaseDC(control.Handle, source);
        g.ReleaseHdc(dest);
        return bitmap;
    }
}
