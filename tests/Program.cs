using System.Diagnostics;

namespace NetQosManager.Tests;

/// <summary>
/// Runs every check and returns the number of failures. No limits are created, changed or deleted.
/// Run elevated as well: only then do traffic capture and the throttle dialog get tested.
/// An optional argument names a file to write the report to.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Check.That("no unhandled exception", false, e.Exception.ToString());

        NetworkMonitor.SessionName = "NetQosManager-Tests-" + Process.GetCurrentProcess().Id;
        Ui.NeverTakeFocus();

        var start = new System.Windows.Forms.Timer { Interval = 1, Enabled = true };
        start.Tick += async (_, _) =>
        {
            start.Stop();
            await RunAll();
            Application.ExitThread();
        };
        Application.Run();

        Check.Note($"{Check.Passed} passed, {Check.Failed} failed");
        if (args.Length > 0) File.WriteAllLines(args[0], Check.Report);
        return Check.Failed;
    }

    private static async Task RunAll()
    {
        try
        {
            Check.Note($"Elevated: {Admin.IsElevated}");
            LogicTests.Run();
            ListTests.Run();
            CoverTests.Run();
            await MainFormTests.Run();
        }
        catch (Exception ex)
        {
            Check.That("all tests ran to the end", false, ex.ToString());
        }
    }
}

internal static class Check
{
    public static readonly List<string> Report = new();
    public static int Passed { get; private set; }
    public static int Failed { get; private set; }

    public static void That(string name, bool ok, string detail = "")
    {
        if (ok) Passed++; else Failed++;
        Note($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  -- " + detail : "")}");
    }

    public static void Note(string text)
    {
        Report.Add(text);
        Console.WriteLine(text);
    }
}
