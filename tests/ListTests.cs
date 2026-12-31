namespace NetQosManager.Tests;

/// <summary>Refreshes the traffic list with random changes and checks what must stay put.</summary>
internal static class ListTests
{
    private const int Refreshes = 250;

    public static void Run()
    {
        using var form = new Form { Size = new Size(900, 420), StartPosition = FormStartPosition.Manual, Location = new Point(50, 50) };
        var list = new TrafficListView();
        for (int i = 0; i < 10; i++) list.Columns.Add("Column " + i, 80);
        form.Controls.Add(list);
        Ui.Hide(form);
        form.Show();

        var random = new Random(7);
        var pool = Enumerable.Range(0, 80)
            .Select(i => new TrafficRow { Key = "row " + i, Pid = i, Process = "process" + i, Proto = "TCP" }).ToList();

        int wrongSelection = 0, wrongScroll = 0, wrongFocus = 0, stalePaint = 0;
        for (int n = 0; n < Refreshes; n++)
        {
            var before = Ui.Field<List<DisplayRow>>(list, "_rows");
            string? selected = list.SelectedRow?.Key;
            int oldTop = Ui.TopIndex(list);
            string? top = oldTop > 0 && oldTop < before.Count ? before[oldTop].Row.Key : null;

            var rows = NextRows(pool, random, n);
            list.SetRows(rows);

            string? expected = rows.Any(r => r.Row.Key == selected) ? selected : null;
            if (list.SelectedRow?.Key != expected || list.SelectedIndices.Count > 1) wrongSelection++;
            if (list.SelectedIndex >= 0 && Ui.FocusedIndex(list) != list.SelectedIndex) wrongFocus++;

            int newIndex = rows.FindIndex(r => r.Row.Key == top);
            int lastPossibleTop = Math.Max(0, rows.Count - Ui.RowsPerPage(list));
            if (top != null && newIndex >= 0 && Ui.TopIndex(list) != Math.Min(newIndex, lastPossibleTop)) wrongScroll++;

            if (n % 4 == 0 && Ui.StalePixels(list) > 0) stalePaint++;

            if (rows.Count > 0 && random.Next(3) == 0) list.SelectRow(random.Next(rows.Count));
            if (rows.Count > 0 && random.Next(3) == 0) list.EnsureVisible(random.Next(rows.Count));
        }

        Check.That($"list: selection follows its row over {Refreshes} random refreshes", wrongSelection == 0, $"{wrongSelection} wrong");
        Check.That("list: keyboard focus follows the selection", wrongFocus == 0, $"{wrongFocus} wrong");
        Check.That("list: scroll position follows its row", wrongScroll == 0, $"{wrongScroll} wrong");
        Check.That("list: everything that changed was redrawn", stalePaint == 0, $"{stalePaint} times not");

        // Prove that the pixel check can fail.
        list.Update();
        using (var g = Graphics.FromHwnd(list.Handle)) g.FillRectangle(Brushes.Red, 0, 60, 200, 40);
        Check.That("list: the redraw check notices a deliberate mistake", Ui.StalePixels(list) > 100);
    }

    /// <summary>Some rows change, disappear or move; now and then the list gets very short or empty.</summary>
    private static List<DisplayRow> NextRows(List<TrafficRow> pool, Random random, int n)
    {
        foreach (var row in pool)
            if (random.Next(4) == 0) row.UpBytesPerSec = random.Next(5) * 1000;

        int count = n % 40 == 39 ? 0 : n % 10 == 9 ? random.Next(1, 8) : pool.Count;
        return pool.Where(_ => random.Next(10) > 0)
            .OrderBy(row => random.Next(6) == 0 ? random.Next(80) : row.Pid)
            .Take(count)
            .Select(row => new DisplayRow(row, -1, 0, true))
            .ToList();
    }
}
