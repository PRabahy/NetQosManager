using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace NetQosManager.Tests;

/// <summary>Checks that need no main window. Nothing here creates, changes or deletes a limit.</summary>
internal static class LogicTests
{
    public static void Run()
    {
        PowerShellRequests();
        JsonAnswers();
        AddressRanges();
        ExitedPrograms();
        ThrottleDialogPrefill();
        WindowsCalls();
        CaptureCallback();
    }

    // ---------------------------------------------------------------- policies

    /// <summary>Sends requests through a real PowerShell, which prints what it received instead of acting on it.</summary>
    private static void PowerShellRequests()
    {
        var create = new PolicyRequest("Limit O'Brien \"x\" é <b>", @"C:\a b\it's.exe", null, 445, "TCP", 100_000_000_000, Temporary: true);
        string received = Echo(create, "$($p.Name)|$($p.App)|$([int]$p.RemotePort)|$($p.Protocol)|$([uint64]$p.BitsPerSecond)|$($p.Temporary)");
        Check.That("policy: a new limit reaches PowerShell intact",
            received == @"Limit O'Brien ""x"" é <b>|C:\a b\it's.exe|445|TCP|100000000000|True", received);

        received = Echo(new { Name = "n", Persistent = false, Bps = 5_500_000UL }, "$($p.Name)|$($p.Persistent)|$([uint64]$p.Bps)");
        Check.That("policy: a changed limit reaches PowerShell intact", received == "n|False|5500000", received);

        received = Echo(new[] { "one", "it's two" }, "$(@($p | % { $_ }).Count)|$(@($p | % { $_ }) -join '+')");
        Check.That("policy: names to delete reach PowerShell intact", received == "2|one+it's two", received);

        var refused = QosService.CreateAsync(create with { App = null, RemotePort = 0 }).GetAwaiter().GetResult();
        Check.That("policy: a limit on all traffic is refused", !refused.Ok && refused.Error.StartsWith("Refused"), refused.Error);
    }

    private static string Echo(object request, string format)
    {
        string base64 = (string)Ui.CallStatic(typeof(QosService), "B64Json", request)!;
        string script = "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [Text.Encoding]::UTF8; " +
            $"$p = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{base64}')) | ConvertFrom-Json; \"{format}\"";
        var start = new ProcessStartInfo("powershell.exe",
            "-NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
        };
        using var powerShell = Process.Start(start)!;
        string output = powerShell.StandardOutput.ReadToEnd();
        powerShell.WaitForExit();
        return output.Trim();
    }

    private static void JsonAnswers()
    {
        static Dictionary<string, object?>? Last(string output) =>
            (Dictionary<string, object?>?)Ui.CallStatic(typeof(QosService), "LastJson", output);

        Check.That("policy: reads the last JSON line", Last("noise\r\n{\"a\":1}\r\n{\"Ok\":true}\r\n")?["Ok"] is true);
        Check.That("policy: broken or missing JSON gives nothing", Last("{oops") == null && Last("hello") == null);

        var numbers = Last("{\"small\":5,\"big\":25000000000,\"negative\":-1,\"none\":null}")!;
        long Number(string name) => (long)Ui.CallStatic(typeof(QosService), "Num", numbers, name)!;
        Check.That("policy: reads numbers of any size",
            Number("small") == 5 && Number("big") == 25_000_000_000 && Number("negative") == -1 && Number("none") == 0 && Number("missing") == 0);
    }

    private static void AddressRanges()
    {
        var cases = new (string Prefix, string Address, bool Inside)[]
        {
            ("192.168.1.0/24", "192.168.1.77", true), ("192.168.1.0/24", "192.168.2.1", false),
            ("10.0.0.5", "10.0.0.5", true), ("10.0.0.5", "10.0.0.6", false),
            ("10.0.0.0/9", "10.127.1.1", true), ("10.0.0.0/9", "10.128.1.1", false),
            ("0.0.0.0/0", "8.8.8.8", true), ("10.0.0.0/8", "::1", false),
            ("fe80::/10", "fe81::1", true), ("fe80::/10", "2001::1", false),
            ("junk", "1.1.1.1", false), ("10.0.0.0/40", "10.0.0.1", false),
        };
        var wrong = cases.Where(c =>
            new QosPolicy { DstPrefix = c.Prefix }.Matches(new TrafficRow { RemoteIp = IPAddress.Parse(c.Address) }) != c.Inside);
        Check.That("policy: address ranges", !wrong.Any(), string.Join(", ", wrong.Select(c => $"{c.Prefix} with {c.Address}")));
    }

    // ---------------------------------------------------------------- programs that have exited

    private static void ExitedPrograms()
    {
        using var seen = StartCmd();
        string before = ProcessNames.Get(seen.Id);
        Stop(seen);
        typeof(ProcessNames).GetField("_readAt", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, -1_000_000L); // names are due again
        string after = ProcessNames.Get(seen.Id);
        Check.That("names: a program keeps its name after it exits", before == "cmd" && after == "cmd", $"{before}, then {after}");

        using var unseen = StartCmd();
        Stop(unseen);
        string never = ProcessNames.Get(unseen.Id);
        Check.That("names: a program that was never seen is marked as exited", never == $"(exited {unseen.Id})", never);
    }

    private static Process StartCmd() =>
        Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;

    private static void Stop(Process process)
    {
        process.Kill();
        process.WaitForExit();
    }

    private static void ThrottleDialogPrefill()
    {
        TrafficRow Row(string process, int pid = 1234, int port = 443) => new() { Pid = pid, Process = process, Proto = "TCP", RemotePort = port };
        void Expect(string what, TrafficRow row, ThrottleFocus focus, string expected)
        {
            using var dialog = new ThrottleDialog(row, Array.Empty<string>(), focus);
            string actual = Describe(dialog);
            Check.That("dialog: " + what, actual == expected, actual);
        }

        Expect("a program is limited by name", Row("firefox"), ThrottleFocus.Auto, "Limit firefox: app firefox.exe");
        Expect("a shared host is limited by port", Row("svchost"), ThrottleFocus.Auto, "Limit port 443: TCP port 443");
        Expect("System traffic is limited by port", Row("System", pid: 4, port: 445), ThrottleFocus.App, "Limit port 445: TCP port 445");
        Expect("an exited program is limited by port", Row("(exited 1234)"), ThrottleFocus.Auto, "Limit port 443: TCP port 443");
        Expect("an exited program is never suggested by name", Row("(exited 1234)"), ThrottleFocus.App, "Limit port 443: TCP port 443");
        Expect("an exited program without a port suggests nothing", Row("(exited 1234)", port: 0), ThrottleFocus.Auto, "Throttle:");
    }

    /// <summary>The policy name and the conditions that are ticked, such as "Limit firefox: app firefox.exe".</summary>
    public static string Describe(ThrottleDialog dialog)
    {
        string text = Ui.Field<TextBox>(dialog, "_name").Text + ":";
        if (Ui.Field<CheckBox>(dialog, "_useApp").Checked) text += " app " + Ui.Field<TextBox>(dialog, "_app").Text;
        if (Ui.Field<CheckBox>(dialog, "_usePort").Checked)
            text += $" {Ui.Field<ComboBox>(dialog, "_proto").SelectedItem} port {Ui.Field<TextBox>(dialog, "_remotePort").Text}";
        return text;
    }

    // ---------------------------------------------------------------- Windows calls

    /// <summary>.NET Framework refuses some signatures only when they are first used, so prepare them all here.</summary>
    private static void WindowsCalls()
    {
        const BindingFlags all = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
        var calls = typeof(MainForm).Assembly.GetTypes().SelectMany(t => t.GetMethods(all))
            .Where(m => (m.Attributes & MethodAttributes.PinvokeImpl) != 0).ToList();

        var refused = new List<string>();
        foreach (var call in calls)
        {
            try { Marshal.Prelink(call); }
            catch (Exception ex) { refused.Add($"{call.Name}: {ex.Message}"); }
        }
        Check.That("native: .NET accepts every Windows call", calls.Count > 20 && refused.Count == 0, $"{calls.Count} checked {string.Join("; ", refused)}");
    }

    /// <summary>Hands the capture code one "TCP data sent" event, the way Windows does.</summary>
    private static unsafe void CaptureCallback()
    {
        using var monitor = new NetworkMonitor();
        byte* data = stackalloc byte[20];
        *(uint*)data = 4242;                // process ID
        *(uint*)(data + 4) = 1500;          // bytes
        *(uint*)(data + 8) = 0x08080808;    // to 8.8.8.8
        *(uint*)(data + 12) = 0x0100007F;   // from 127.0.0.1
        *(ushort*)(data + 16) = 0xBB01;     // ports, in network byte order
        *(ushort*)(data + 18) = 0x3412;

        EVENT_RECORD record = default;
        record.EventHeader.ProviderId = NetworkMonitor.ProviderGuid;
        record.EventHeader.EventDescriptor.Id = 10;
        record.UserData = (nint)data;
        record.UserDataLength = 20;

        var callback = (EventRecordCallback)Delegate.CreateDelegate(typeof(EventRecordCallback), monitor, "OnEvent");
        ((delegate* unmanaged[Stdcall]<EVENT_RECORD*, void>)Marshal.GetFunctionPointerForDelegate(callback))(&record);
        GC.KeepAlive(callback);

        var seen = new List<ConnSnapshot>();
        monitor.Snapshot(seen);
        Check.That("native: a captured event is counted",
            seen.Count == 1 && seen[0].Sent == 1500 && seen[0].Key.Pid == 4242 && seen[0].Key.RemoteAddress.ToString() == "8.8.8.8");
    }
}
