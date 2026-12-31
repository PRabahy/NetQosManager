using System.Runtime.InteropServices;

namespace NetQosManager;

/// <summary>One line in the traffic list: the data plus how to draw it in flat or tree view.</summary>
internal readonly record struct DisplayRow(TrafficRow Row, int Image, int Indent, bool ShowProcess);

/// <summary>
/// Traffic list in virtual mode. Text is only formatted for rows on screen, and a refresh repaints only the
/// rows whose text changed. Painting is by far the biggest cost of a refresh, so this is what keeps idle CPU low.
/// </summary>
internal sealed class TrafficListView : DoubleBufferedListView
{
    private const int LVM_GETTOPINDEX = 0x1027, LVM_GETCOUNTPERPAGE = 0x1028, LVM_SETITEMCOUNT = 0x102F;
    private const int LVSICF_NOINVALIDATEALL = 1;
    private const int WM_REFLECT_NOTIFY = 0x204E, NM_CUSTOMDRAW = -12;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr hWnd, int msg, nint wParam, nint lParam);

    private List<DisplayRow> _rows = new();
    private Dictionary<int, ListViewItem> _items = new(); // handed to the control since the last SetRows

    public TrafficListView()
    {
        MultiSelect = false;
        VirtualMode = true;
    }

    // SelectedItems isn't available in virtual mode.
    public int SelectedIndex => SelectedIndices.Count > 0 ? SelectedIndices[0] : -1;
    public TrafficRow? SelectedRow => SelectedIndex is >= 0 and var i ? _rows[i].Row : null;
    public ListViewItem? SelectedRowItem => SelectedIndex is >= 0 and var i ? GetItem(i) : null;

    public int IndexOfKey(string? key) => key == null ? -1 : _rows.FindIndex(r => r.Row.Key == key);

    public void SelectRow(int index)
    {
        SelectedIndices.Clear();
        if (index < 0) return;
        SelectedIndices.Add(index);
        FocusedItem = Items[index]; // not GetItem: the control must have handed the item out for it to know its index
    }

    /// <summary>Shows new contents, keeping the selection and scroll position on the same rows.</summary>
    public void SetRows(List<DisplayRow> rows)
    {
        int oldSelected = SelectedIndex;
        string? selectedKey = oldSelected >= 0 ? _rows[oldSelected].Row.Key : null;
        // A list scrolled to the very top stays there, so the first rows never drift out of view.
        int oldTop = TopIndex;
        string? topKey = oldTop > 0 && oldTop < _rows.Count ? _rows[oldTop].Row.Key : null;

        var before = _items;
        _items = new Dictionary<int, ListViewItem>(before.Count);
        _rows = rows;
        VirtualListSize = rows.Count;

        int selected = IndexOfKey(selectedKey);
        if (selected != oldSelected) SelectRow(selected);

        int top = IndexOfKey(topKey);
        if (top >= 0 && top != TopIndex) TopItem = Items[top];

        if (!IsHandleCreated) return;
        int first = TopIndex;
        int last = Math.Min(rows.Count - 1, first + (int)SendMessage(Handle, LVM_GETCOUNTPERPAGE, 0, 0) + 1);
        for (int i = first; i <= last; i++)
            if (!before.TryGetValue(i, out var old) || !LooksSame(old, GetItem(i)))
                RedrawItems(i, i, invalidateOnly: true);
    }

    protected override void WndProc(ref Message m)
    {
        // By default every change of the row count repaints the whole list, even for rows that are off screen.
        if (m.Msg == LVM_SETITEMCOUNT) m.LParam = (IntPtr)LVSICF_NOINVALIDATEALL;

        // WinForms handles a custom draw callback for every cell, only to support colors and fonts not used here.
        if (m.Msg == WM_REFLECT_NOTIFY && Marshal.ReadInt32(m.LParam, 2 * IntPtr.Size) == NM_CUSTOMDRAW)
        {
            m.Result = IntPtr.Zero; // CDRF_DODEFAULT
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnRetrieveVirtualItem(RetrieveVirtualItemEventArgs e) => e.Item = GetItem(e.ItemIndex);

    /// <summary>Type-to-find by process name, which the control can't do by itself in virtual mode.</summary>
    protected override void OnSearchForVirtualItem(SearchForVirtualItemEventArgs e)
    {
        if (!e.IsTextSearch || string.IsNullOrEmpty(e.Text)) return;
        for (int n = 0; n < _rows.Count; n++)
        {
            int i = (e.StartIndex + n) % _rows.Count;
            if (!_rows[i].ShowProcess || !_rows[i].Row.Process.StartsWith(e.Text, StringComparison.OrdinalIgnoreCase)) continue;
            e.Index = i;
            return;
        }
    }

    private int TopIndex => IsHandleCreated ? (int)SendMessage(Handle, LVM_GETTOPINDEX, 0, 0) : 0;

    private ListViewItem GetItem(int index)
    {
        if (_items.TryGetValue(index, out var item)) return item;
        if (index < 0 || index >= _rows.Count) return new ListViewItem(new string[Columns.Count]);
        return _items[index] = MakeItem(_rows[index]);
    }

    private static ListViewItem MakeItem(DisplayRow d)
    {
        var r = d.Row;
        return new ListViewItem(new[]
        {
            d.ShowProcess ? r.Process : "", d.ShowProcess ? r.Pid.ToString() : "", r.Proto, r.Local, r.Remote,
            Fmt.Rate(r.UpBytesPerSec), Fmt.Rate(r.DownBytesPerSec), Fmt.Bytes(r.Sent), Fmt.Bytes(r.Recv), r.State,
        }, d.Image)
        { Tag = r, IndentCount = d.Indent };
    }

    private static bool LooksSame(ListViewItem a, ListViewItem b)
    {
        if (a.ImageIndex != b.ImageIndex || a.IndentCount != b.IndentCount) return false;
        for (int i = 0; i < b.SubItems.Count; i++)
            if (a.SubItems[i].Text != b.SubItems[i].Text) return false;
        return true;
    }
}
