using System.Diagnostics;
using Microsoft.Win32;

namespace NetQosManager.Tests;

/// <summary>Uses the real main window with this PC's real traffic. It is invisible and never takes the focus.</summary>
internal static class MainFormTests
{
    private const int FirstRowsMs = 3000;

    private static MainForm _form = null!;
    private static TrafficListView _list = null!;
    private static System.Windows.Forms.Timer _timer = null!;
    private static CheckBox _hideIdle = null!, _groupByProcess = null!;
    private static ComboBox _refreshRate = null!;

    private static List<DisplayRow> Rows => Ui.Field<List<DisplayRow>>(_list, "_rows");
    private static bool Covered => Ui.Field<bool>(_form, "_covered");

    public static async Task Run()
    {
        Open();
        try
        {
            await WaitUntil(() => !Ui.Field<bool>(_form, "_busy") && Rows.Count > 0, 15_000);
            if (Admin.IsElevated) await Task.Delay(FirstRowsMs); // let some traffic arrive

            FirstView();
            await Sorting();
            await LiveRefreshes();
            await TypeToFind();
            CopyRow();
            await RightClickMenu();
            await ProcessTree();
            await RefreshRate();
            SavedRefreshRate();
            await Minimizing();
            await ThrottleButton();
            await Covering(); // last, because it moves the window
        }
        finally
        {
            _form.Close();
        }
    }

    private static void Open()
    {
        _form = new MainForm { StartPosition = FormStartPosition.Manual };
        // Partly beyond the screen edge, so that the user's own windows never cover it completely.
        _form.Location = new Point(SystemInformation.VirtualScreen.Right - 700, 100);
        _list = Ui.Field<TrafficListView>(_form, "_traffic");
        _timer = Ui.Field<System.Windows.Forms.Timer>(_form, "_timer");
        _hideIdle = Ui.Field<CheckBox>(_form, "_hideIdle");
        _groupByProcess = Ui.Field<CheckBox>(_form, "_groupByProcess");
        _refreshRate = Ui.Field<ComboBox>(_form, "_refreshRate");
        _refreshRate.SelectedIndex = 0; // whatever the user has chosen
        Ui.Hide(_form);
        _list.ContextMenuStrip!.Opacity = 0;
        _form.Show();
    }

    private static async Task<long> WaitUntil(Func<bool> done, int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.ElapsedMilliseconds < timeoutMs) await Task.Delay(10);
        return watch.ElapsedMilliseconds;
    }

    private static Task<long> NextRefresh(int timeoutMs)
    {
        var before = Rows;
        return WaitUntil(() => !ReferenceEquals(before, Rows), timeoutMs);
    }

    // ---------------------------------------------------------------- the list

    private static void FirstView()
    {
        if (Admin.IsElevated)
            Check.That("window: traffic capture is running", Ui.Field<NetworkMonitor?>(_form, "_monitor") != null, Ui.Field<Label>(_form, "_bannerText").Text);
        else
            Check.That("window: throttling is off without admin rights", !Ui.Field<Button>(_form, "_throttle").Enabled);
        Check.That("window: shows connections", Rows.Count > 0, $"{Rows.Count} rows");

        int active = Rows.Count;
        _hideIdle.Checked = false;
        Check.That("window: idle connections can be shown", Rows.Count >= active && _list.VirtualListSize == Rows.Count, $"{active}, then {Rows.Count}");

        var established = ConnectionTable.Read().Where(t => t.State == "Established")
            .Select(t => $"{t.Pid}|TCP|{Fmt.Endpoint(t.LocalIp, t.LocalPort)}|{Fmt.Endpoint(t.RemoteIp!, t.RemotePort)}").ToHashSet();
        Ui.Call(_form, "OnTick");
        var shown = Rows.Where(r => established.Contains(r.Row.Key)).ToList();
        Check.That("window: shows the state of TCP connections", shown.Count > 0 && shown.All(r => r.Row.State != ""), $"{shown.Count} checked");

        var totals = Ui.Field<Label>(_form, "_totals");
        int needed = TextRenderer.MeasureText(totals.Text, totals.Font).Width;
        Check.That("window: the total speed fits its label", totals.Text.Length > 0 && needed <= totals.Width, $"\"{totals.Text}\" needs {needed} of {totals.Width}");
    }

    private static async Task Sorting()
    {
        var compare = new Comparison<TrafficRow>[]
        {
            (a, b) => string.Compare(a.Process, b.Process, StringComparison.OrdinalIgnoreCase),
            (a, b) => a.Pid.CompareTo(b.Pid),
            (a, b) => string.CompareOrdinal(a.Proto, b.Proto),
            (a, b) => Fmt.CompareEndpoints(a.LocalIp, a.LocalPort, b.LocalIp, b.LocalPort),
            (a, b) => Fmt.CompareEndpoints(a.RemoteIp, a.RemotePort, b.RemoteIp, b.RemotePort),
            (a, b) => a.UpBytesPerSec.CompareTo(b.UpBytesPerSec),
            (a, b) => a.DownBytesPerSec.CompareTo(b.DownBytesPerSec),
            (a, b) => a.Sent.CompareTo(b.Sent),
            (a, b) => a.Recv.CompareTo(b.Recv),
            (a, b) => string.Compare(a.State, b.State, StringComparison.OrdinalIgnoreCase),
        };
        var sort = Ui.Field<SortState>(_form, "_trafficSort");

        _timer.Stop();
        for (int column = 0; column < compare.Length; column++)
        {
            for (int click = 1; click <= 2; click++)
            {
                _list.SelectRow(Rows.Count / 2);
                string? selected = _list.SelectedRow?.Key;
                var before = Rows;
                Ui.ClickHeader(_list, column);
                await WaitUntil(() => !ReferenceEquals(before, Rows), 1000);

                var rows = Rows.Select(r => r.Row).ToList();
                bool ordered = sort.Column == column &&
                    rows.Zip(rows.Skip(1), (a, b) => sort.Apply(compare[column](a, b)) <= 0).All(ok => ok);
                bool selectionKept = _list.SelectedRow?.Key == selected;
                int stale = Ui.StalePixels(_list);
                Check.That($"sort: {_list.Columns[column].Text}", ordered && selectionKept && stale == 0,
                    $"ordered={ordered}, selection kept={selectionKept}, stale pixels={stale}");
            }
        }
        Ui.ClickHeader(_list, 0); // back to process names, A to Z
        await Task.Delay(100);
        _timer.Start();
    }

    private static async Task LiveRefreshes()
    {
        int page = Ui.RowsPerPage(_list);
        if (Rows.Count > page + 6)
        {
            _list.EnsureVisible(page + 4);
            _list.SelectRow(Ui.TopIndex(_list) + 3);
            string top = Rows[Ui.TopIndex(_list)].Row.Key, selected = _list.SelectedRow!.Key;
            int moved = 0;
            for (int i = 0; i < 4; i++)
            {
                await NextRefresh(3000);
                if (_list.IndexOfKey(top) >= 0 && Rows[Ui.TopIndex(_list)].Row.Key != top) moved++;
                if (_list.IndexOfKey(selected) >= 0 && _list.SelectedRow?.Key != selected) moved++;
            }
            Check.That("window: scrolling and selection stay put during refreshes", moved == 0, $"moved {moved} times");
        }
        else Check.Note($"skipped: scrolling, because {Rows.Count} rows fit on one page");
        Check.That("window: everything that changed was redrawn", Ui.StalePixels(_list) == 0);
    }

    private static async Task TypeToFind()
    {
        string name = Rows.Select(r => r.Row.Process).Last(p => char.IsLetter(p[0]));
        string typed = name.Substring(0, Math.Min(4, name.Length));
        _list.SelectRow(0);
        await Task.Delay(1100); // Windows starts a new search after a pause
        Ui.Type(_list, typed);
        Check.That("window: typing finds a program", _list.SelectedRow?.Process.StartsWith(typed, StringComparison.OrdinalIgnoreCase) == true,
            $"typed {typed}, found {_list.SelectedRow?.Process}");
    }

    /// <summary>Uses the clipboard and puts its text back.</summary>
    private static void CopyRow()
    {
        string? saved = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        if (saved == null && Clipboard.GetDataObject()?.GetFormats().Length > 0)
        {
            Check.Note("skipped: copying, because the clipboard holds something other than text");
            return;
        }

        try
        {
            string expected = string.Join("\t", _list.SelectedRowItem!.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text));
            Ui.Press(_list, Keys.C, ctrl: true);
            Check.That("window: Ctrl+C copies the row", Clipboard.GetText() == expected);

            Clipboard.SetText("something else");
            var menu = _list.ContextMenuStrip!;
            menu.Show(_list, new Point(40, 60));
            menu.Items.Cast<ToolStripItem>().First(i => i.Text == "Copy row").PerformClick();
            menu.Close();
            Check.That("window: the menu copies the row", Clipboard.GetText() == expected);
        }
        finally
        {
            if (saved != null) Clipboard.SetText(saved);
            else Clipboard.Clear();
        }
    }

    private static async Task RightClickMenu()
    {
        _list.EnsureVisible(0);
        string clicked = Rows[1].Row.Key;
        Ui.RightClickRow(_list, 1);
        var menu = _list.ContextMenuStrip!;
        await WaitUntil(() => menu.Visible, 2000);
        Check.That("menu: opens for the row that was clicked", menu.Visible && _list.SelectedRow?.Key == clicked);

        var before = Rows;
        await Task.Delay(1500);
        Check.That("menu: rows hold still while it is open", ReferenceEquals(before, Rows));
        menu.Close();
        await NextRefresh(3000);
        Check.That("menu: refreshes go on after it closes", !ReferenceEquals(before, Rows));
    }

    // ---------------------------------------------------------------- group by process

    private static async Task ProcessTree()
    {
        _timer.Stop();
        _groupByProcess.Checked = true;
        Check.That("tree: one row per process", Rows.Count > 0 && Rows.All(r => r.Row.IsGroup) && Rows.Select(r => r.Row.Pid).Distinct().Count() == Rows.Count);

        int pid = Rows.OrderByDescending(r => r.Row.Connections).First().Row.Pid;
        int Parent() => _list.IndexOfKey("P|" + pid);
        bool Open() => Parent() + 1 < Rows.Count && !Rows[Parent() + 1].Row.IsGroup;
        void Click(int x, bool twice = false)
        {
            _list.EnsureVisible(Parent());
            Ui.ClickRow(_list, Parent(), x, twice);
        }

        const int arrow = 11, name = 120;
        Click(arrow);
        Check.That("tree: clicking the arrow expands", Open());
        var child = _list.Items[Parent() + 1];
        Check.That("tree: connections are indented under their process", child.IndentCount == 1 && child.Text == "");
        Click(arrow);
        Check.That("tree: clicking the arrow again collapses", !Open());
        Click(name, twice: true);
        Check.That("tree: a double-click expands", Open());
        Click(name, twice: true);
        Check.That("tree: another double-click collapses", !Open());

        _list.SelectRow(Parent());
        Ui.Press(_list, Keys.Right);
        Check.That("tree: the right arrow key expands", Open());
        _list.SelectRow(Parent() + 1);
        Ui.Press(_list, Keys.Left);
        Check.That("tree: the left arrow key jumps to the process", Open() && _list.SelectedIndex == Parent() && Ui.FocusedIndex(_list) == Parent());
        Ui.Press(_list, Keys.Left);
        Check.That("tree: the left arrow key then collapses", !Open());
        Check.That("tree: everything that changed was redrawn", Ui.StalePixels(_list) == 0);

        _groupByProcess.Checked = false;
        _timer.Start();
        await NextRefresh(3000);
    }

    // ---------------------------------------------------------------- how often it refreshes

    private static async Task RefreshRate()
    {
        await NextRefresh(3000);
        long everySecond = await NextRefresh(4000);
        _refreshRate.SelectedIndex = 1;
        long everyTwo = await NextRefresh(5000);
        Check.That("rate: 1 s and 2 s refresh that often", everySecond is > 700 and < 1400 && everyTwo is > 1700 and < 2500, $"{everySecond} ms, {everyTwo} ms");

        _refreshRate.SelectedIndex = 2;
        Check.That("rate: 5 s sets the timer", _timer.Interval == 5000);
        _refreshRate.SelectedIndex = 0;
        Check.That("rate: back to 1 s", _timer.Interval == 1000);
    }

    /// <summary>Picks another rate, opens a second window that should start with it, and puts the user's choice back.</summary>
    private static void SavedRefreshRate()
    {
        const string key = @"Software\NetQosManager", value = "RefreshSeconds";
        object? saved;
        bool existed;
        using (var before = Registry.CurrentUser.OpenSubKey(key))
        {
            existed = before != null;
            saved = before?.GetValue(value);
        }

        try
        {
            _refreshRate.SelectedIndex = 1;
            Ui.Call(_refreshRate, "OnSelectionChangeCommitted", EventArgs.Empty);
            using var second = new MainForm();
            Check.That("rate: the choice is remembered", Ui.Field<ComboBox>(second, "_refreshRate").SelectedIndex == 1);
        }
        finally
        {
            _refreshRate.SelectedIndex = 0;
            if (!existed) Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
            else
            {
                using var after = Registry.CurrentUser.CreateSubKey(key);
                if (saved != null) after.SetValue(value, saved);
                else after.DeleteValue(value, throwOnMissingValue: false);
            }
        }
    }

    private static async Task Minimizing()
    {
        _form.WindowState = FormWindowState.Minimized;
        await Task.Delay(200);
        Check.That("minimized: samples every 10 s", _timer.Interval == 10_000 && !Covered);
        var before = Rows;
        Ui.Call(_form, "OnTick");
        Check.That("minimized: the list isn't updated", ReferenceEquals(before, Rows));

        _form.WindowState = FormWindowState.Normal;
        long wait = await NextRefresh(3000);
        Check.That("restored: refreshes right away", wait < 700 && _timer.Interval == 1000, $"{wait} ms");
        Check.That("restored: everything was redrawn", Ui.StalePixels(_list) == 0);
    }

    private static async Task Covering()
    {
        CoverTests.MoveBeyondScreen(_form);
        _refreshRate.SelectedIndex = 2; // 5 s, to see that coming back into view doesn't take that long
        Ui.Call(_form, "OnTick");
        Check.That("covered: not yet", !Covered);

        _list.SelectRow(1);
        string selected = _list.SelectedRow!.Key;
        using var cover = CoverTests.Window();
        Ui.Call(_form, "OnTick");
        Check.That("covered: noticed", Covered && _timer.Interval == 1000);

        var before = Rows;
        long sampled = SampledAt;
        await Task.Delay(2500);
        Check.That("covered: nothing is updated", ReferenceEquals(before, Rows) && SampledAt == sampled);

        SampledAt = sampled - 10_000; // as if 10 seconds had passed
        await WaitUntil(() => SampledAt >= sampled, 2000);
        Check.That("covered: counters are still read every 10 s", SampledAt >= sampled && ReferenceEquals(before, Rows));

        cover.Width -= 60;
        long wait = await NextRefresh(5000);
        Check.That("uncovered: refreshes within about a second", wait < 1300 && _timer.Interval == 5000, $"{wait} ms");
        Check.That("uncovered: selection kept and everything redrawn",
            (_list.SelectedRow?.Key == selected || _list.IndexOfKey(selected) < 0) && Ui.StalePixels(_list) == 0);

        cover.Width += 60;
        Ui.Call(_form, "OnTick");
        Check.That("covered: noticed again", Covered);
        CoverTests.SendToBack(cover);
        Ui.Call(_form, "OnActivated", EventArgs.Empty);
        wait = await NextRefresh(5000);
        Check.That("brought to the front: refreshes at once", wait < 200, $"{wait} ms");
    }

    private static long SampledAt
    {
        get => Ui.Field<long>(_form, "_sampledAt");
        set => Ui.SetField(_form, "_sampledAt", value);
    }

    // ---------------------------------------------------------------- limits

    /// <summary>Opens the throttle dialog and cancels it.</summary>
    private static async Task ThrottleButton()
    {
        if (!Admin.IsElevated) return;

        var row = Rows.Select(r => r.Row).First(r => r.HasProgram && r.RemotePort > 0 && r.Process != "svchost");
        _list.SelectRow(_list.IndexOfKey(row.Key));
        int policies = Ui.Field<List<QosPolicy>>(_form, "_policyList").Count;

        string shown = "no dialog";
        var cancel = new System.Windows.Forms.Timer { Interval = 10, Enabled = true };
        cancel.Tick += (_, _) =>
        {
            if (Application.OpenForms.OfType<ThrottleDialog>().FirstOrDefault() is not { } dialog) return;
            cancel.Stop();
            shown = LogicTests.Describe(dialog);
            dialog.DialogResult = DialogResult.Cancel;
        };
        Ui.Field<Button>(_form, "_throttle").PerformClick();
        await WaitUntil(() => !cancel.Enabled, 3000);
        cancel.Stop();
        Check.That("throttle: the dialog is filled in from the selected row", shown.EndsWith($": app {row.Process}.exe"), $"{row.Process}: {shown}");

        await (Task)Ui.Call(_form, "RefreshPoliciesAsync", new object?[] { null })!;
        Check.That("throttle: cancelling creates nothing", Ui.Field<List<QosPolicy>>(_form, "_policyList").Count == policies, $"{policies} policies");
    }
}
