using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NetQosManager.Tests;

/// <summary>Checks which windows count as hiding the one below. Uses real windows, placed beyond the screen edge.</summary>
internal static class CoverTests
{
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    private const int HWND_TOP = 0, HWND_BOTTOM = 1;
    private const int GWL_EXSTYLE = -20, WS_EX_LAYERED = 0x80000, LWA_ALPHA = 2;
    private const int Left = -5000, Top = 100, Width = 1250, Height = 800;

    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hWnd, int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint hWnd, int index, nint value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hWnd, uint key, byte alpha, uint flags);

    public static void Run()
    {
        using var target = Window();
        void Expect(string name, bool hidden, params Form[] above)
        {
            Check.That("cover: " + name, WindowCover.IsHidden(target.Handle) == hidden, $"expected {(hidden ? "hidden" : "visible")}");
            foreach (var form in above) form.Dispose();
        }

        Expect("nothing above", false);
        Expect("one window over all of it", true, Window());
        Expect("two windows that cover it together", true, Window(width: Width / 2), Window(Left + Width / 2, Width - Width / 2));
        Expect("a strip still showing", false, Window(width: Width - 40));

        var translucent = Window();
        translucent.Opacity = 0.8;
        Expect("a translucent window", false, translucent);

        var layered = Window();
        SetWindowLongPtrW(layered.Handle, GWL_EXSTYLE, GetWindowLongPtrW(layered.Handle, GWL_EXSTYLE) | WS_EX_LAYERED);
        SetLayeredWindowAttributes(layered.Handle, 0, 255, LWA_ALPHA);
        Expect("a layered window that is fully opaque", true, layered);

        var seeThrough = Window();
        seeThrough.TransparencyKey = seeThrough.BackColor;
        Expect("a window with a see-through color", false, seeThrough);

        var overlay = Window();
        Ui.MakeClickThrough(overlay);
        Expect("a click-through overlay", false, overlay);

        var round = Window();
        using (var ellipse = new GraphicsPath())
        {
            ellipse.AddEllipse(0, 0, Width, Height);
            round.Region = new Region(ellipse);
        }
        Expect("a round window", false, round);

        var minimized = Window();
        minimized.WindowState = FormWindowState.Minimized;
        Expect("a minimized window", false, minimized);

        var invisible = Window();
        invisible.Hide();
        Expect("an invisible window", false, invisible);

        var behind = Window();
        SendToBack(behind);
        Expect("a window behind it", false, behind);
    }

    /// <summary>An opaque window on top of the others.</summary>
    public static Form Window(int left = Left, int width = Width)
    {
        var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, ShowInTaskbar = false,
            Location = new Point(left, Top), Size = new Size(width, Height), BackColor = Color.Teal,
        };
        form.Show();
        SetWindowPos(form.Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        return form;
    }

    public static void SendToBack(Form form) =>
        SetWindowPos(form.Handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>Moves a window to where <see cref="Window"/> puts its windows.</summary>
    public static void MoveBeyondScreen(Form form) =>
        SetWindowPos(form.Handle, HWND_TOP, Left, Top, Width, Height, SWP_NOACTIVATE);
}
