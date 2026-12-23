using System.Runtime.CompilerServices;

/// <summary>On-demand help, including disabled controls, scoped to one window's lifetime.</summary>
internal sealed class ControlHelp : IMessageFilter, IDisposable
{
    sealed record Entry(string Title, string Description, Func<string?>? Unavailable);

    static readonly ConditionalWeakTable<Control, Entry> entries = new();
    static readonly ConditionalWeakTable<Control, string> details = new();
    static readonly ConditionalWeakTable<DataGridView, Func<int, int, string?>> gridDetails = new();
    static readonly ConditionalWeakTable<Form, ControlHelp> windows = new();
    readonly Form owner;
    HelpPopup? popup;
    bool listening;
    bool disposed;

    public static void Set(Control control, string title, string description, Func<string?>? unavailable = null)
    {
        entries.AddOrUpdate(control, new(title, description, unavailable));
        control.AccessibleDescription = description + " Right-click or press F1 for help.";
    }

    // A changing value is separate from the action explanation and from its accessible description.
    public static void SetDetail(Control control, string? detail)
    {
        if (string.IsNullOrEmpty(detail))
            details.Remove(control);
        else if (DetailFor(control) != detail)
            details.AddOrUpdate(control, detail);
    }

    public static string DetailFor(Control control) => details.TryGetValue(control, out var detail) ? detail : "";

    public static void SetGridDetail(DataGridView grid, Func<int, int, string?> getDetail) =>
        gridDetails.AddOrUpdate(grid, getDetail);

    internal static string GridDetailFor(DataGridView grid, int row, int column)
    {
        if (column < 0 || column >= grid.Columns.Count || row < -1 || row >= grid.Rows.Count)
            return "";
        if (gridDetails.TryGetValue(grid, out var getDetail) && getDetail(row, column) is { Length: > 0 } detail)
            return detail;
        var cell = row == -1 ? grid.Columns[column].HeaderCell : grid.Rows[row].Cells[column];
        if (cell.ToolTipText is { Length: > 0 } tip)
            return tip;
        return cell.FormattedValue is string value ? value : "";
    }

    public static ControlHelp Enable(Form form) => windows.GetValue(form, key => new(key));

    ControlHelp(Form owner)
    {
        this.owner = owner;
        owner.HandleCreated += HandleCreated;
        owner.HandleDestroyed += HandleDestroyed;
        owner.Disposed += OwnerDisposed;
        owner.HelpRequested += OwnerHelpRequested;
        owner.VisibleChanged += OwnerVisibleChanged;
        if (owner.IsHandleCreated)
            Listen();
    }

    void HandleCreated(object? sender, EventArgs e) => Listen();

    void HandleDestroyed(object? sender, EventArgs e)
    {
        StopListening();
        Close();
    }

    void OwnerDisposed(object? sender, EventArgs e) => Dispose();

    void OwnerVisibleChanged(object? sender, EventArgs e)
    {
        if (!owner.Visible)
            Close();
    }

    void OwnerHelpRequested(object? sender, HelpEventArgs e)
    {
        // Native controls can send WM_HELP directly, outside the queued-key filter.
        if (!e.Handled && ShowHelp(FocusedControl()))
            e.Handled = true;
    }

    void Listen()
    {
        if (!listening && !disposed)
        {
            Application.AddMessageFilter(this);
            listening = true;
        }
    }

    void StopListening()
    {
        if (listening)
        {
            Application.RemoveMessageFilter(this);
            listening = false;
        }
    }

    public bool PreFilterMessage(ref Message message)
    {
        if (disposed || !owner.Visible || !owner.Enabled)
            return false;
        // F10 also arrives as WM_SYSKEYDOWN, even without Alt.
        const int rightDown = 0x0204,
            rightUp = 0x0205,
            keyDown = 0x0100,
            systemKeyDown = 0x0104;
        if (message.Msg is not (rightDown or rightUp or keyDown or systemKeyDown))
            return false;
        bool keyboard = message.Msg is keyDown or systemKeyDown;
        var source = Control.FromChildHandle(message.HWnd);
        bool inPopup = popup?.Visible == true && (source == popup || source != null && popup.Contains(source));
        var keyCode = (Keys)message.WParam;
        bool editingSelection =
            inPopup
            && source is TextBoxBase
            && keyCode != Keys.Escape
            && (Control.ModifierKeys != Keys.None || keyCode is Keys.Home or Keys.End);
        if (
            keyboard
            && !editingSelection
            && popup?.Visible == true
            && (inPopup || source?.FindForm() == owner || popup.ContainsFocus)
            && popup.HandleNavigationKey(keyCode)
        )
            return true;
        if (keyboard && inPopup && (Keys)message.WParam == Keys.F1 && Control.ModifierKeys == Keys.None)
            return true;
        if (source?.FindForm() != owner)
            return false;

        Control target;
        Point? point = null;
        if (keyboard)
        {
            var key = (Keys)message.WParam;
            bool requested =
                (key == Keys.F1 && Control.ModifierKeys == Keys.None)
                || key == Keys.Apps
                || (key == Keys.F10 && Control.ModifierKeys == Keys.Shift);
            if (!requested)
                return false;
            // F1 is available throughout the window; context-menu keys remain
            // scoped to registered controls so editors keep their own menus.
            if (key == Keys.F1)
                return ShowHelp(source == owner ? FocusedControl() : source);
            target = source;
        }
        else
        {
            // Windows routes mouse messages for disabled buttons to their parent.
            // Resolve the point through the visible control tree without skipping disabled children.
            long position = message.LParam.ToInt64();
            point = source.PointToScreen(new Point(unchecked((short)position), unchecked((short)(position >> 16))));
            target = AtPoint(owner, point.Value);
        }
        if (ContextAt(target, point, out var scope) is not { } entry)
            return false;
        if (message.Msg != rightDown)
            Show(scope, entry, point);
        return true;
    }

    Control? FocusedControl()
    {
        Control current = owner;
        while (current is ContainerControl container && container.ActiveControl is { } active && active != current)
            current = active;
        return current;
    }

    static Entry? Registered(Control control)
    {
        string detail = DetailFor(control);
        if (entries.TryGetValue(control, out var entry))
            return detail.Length == 0 || detail == entry.Description
                ? entry
                : entry with
                {
                    Description = entry.Description + "\n\n" + detail,
                };
        if (detail.Length == 0)
            return null;
        return new(
            control.AccessibleName is { Length: > 0 } title && title != detail ? title : "Details",
            detail,
            null
        );
    }

    Entry? ContextAt(Control target, Point? point, out Control scope)
    {
        scope = target;
        for (Control? current = target; current != null; current = current.Parent)
        {
            if (
                current.ContextMenuStrip != null
                || current is TextBoxBase or ToolStrip
                || current is ComboBox combo && combo.DropDownStyle != ComboBoxStyle.DropDownList
            )
                return null;
            if (current == owner)
                break;
        }
        Label? valueLabel = null;
        for (Control? current = target; current != null; current = current.Parent)
        {
            scope = current;
            if (current is DataGridView grid)
            {
                int row,
                    column;
                if (point is { } screen)
                {
                    Point local = grid.PointToClient(screen);
                    var hit = grid.HitTest(local.X, local.Y);
                    if (hit.Type is not (DataGridViewHitTestType.Cell or DataGridViewHitTestType.ColumnHeader))
                        return null;
                    (row, column) = (hit.RowIndex, hit.ColumnIndex);
                }
                else if (grid.CurrentCell is { } cell)
                    (row, column) = (cell.RowIndex, cell.ColumnIndex);
                else
                    return null;
                var col = grid.Columns[column];
                if (
                    col.ContextMenuStrip != null
                    || (
                        row == -1
                            ? col.HeaderCell.ContextMenuStrip != null
                            : grid.Rows[row].ContextMenuStrip != null
                                || grid.Rows[row].Cells[column].ContextMenuStrip != null
                    )
                )
                    return null;
                string text = GridDetailFor(grid, row, column);
                if (text.Length == 0)
                    return null;
                return new(col.HeaderText.Length == 0 ? "Details" : col.HeaderText, text, null);
            }
            if (current is TabControl tabs && current == target)
            {
                var page = tabs.SelectedTab;
                if (point is { } screen)
                {
                    Point local = tabs.PointToClient(screen);
                    page = null;
                    for (int i = 0; i < tabs.TabCount; i++)
                        if (tabs.GetTabRect(i).Contains(local))
                        {
                            page = tabs.TabPages[i];
                            break;
                        }
                }
                if (page == null || page.ContextMenuStrip != null)
                    return null;
                if (page.ToolTipText.Length > 0)
                    return new(page.Text, page.ToolTipText, null);
                return Registered(page);
            }
            if (Registered(current) is { } entry)
                return entry;
            if (valueLabel == null && current is Label { Text.Length: > 0 } label)
                valueLabel = label;
            if (current == owner)
                break;
        }
        if (valueLabel == null)
            return null;
        scope = valueLabel;
        return new("Details", valueLabel.Text, null);
    }

    bool ShowHelp(Control? source)
    {
        if (disposed || !owner.Visible || !owner.Enabled)
            return false;
        // Each embedded or detached form owns its help. Delegate into the
        // focused workspace instead of falling back to the main shell.
        if (source?.FindForm() is { } nested && nested != owner)
            return Enable(nested).ShowHelp(source);
        for (var target = source; target != null; target = target.Parent)
        {
            if (Registered(target) is { } entry)
            {
                Show(target, entry);
                return true;
            }
            if (target == owner)
                break;
        }
        ShowOverview();
        return true;
    }

    public void ShowOverview()
    {
        if (disposed || !owner.Visible || !owner.Enabled)
            return;
        var topic = HelpTopics.ForWindow(owner.GetType().Name, owner.Text);
        Show(owner, new(topic.Title, topic.Description, null));
    }

    static Control AtPoint(Control root, Point screenPoint)
    {
        while (root.GetChildAtPoint(root.PointToClient(screenPoint), GetChildAtPointSkip.Invisible) is { } child)
            root = child;
        return root;
    }

    void Show(Control target, Entry entry, Point? point = null)
    {
        Close();
        popup?.Dispose();
        string? unavailable = target.Enabled
            ? null
            : entry.Unavailable?.Invoke() ?? "This action is currently unavailable.";
        popup = new HelpPopup(owner, target, entry.Title, entry.Description, unavailable);
        popup.ShowAt(point);
    }

    void Close() => popup?.Close();

    internal ToolStripDropDown? DiagnosticPopup => popup;

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        StopListening();
        Close();
        popup?.Dispose();
        owner.HandleCreated -= HandleCreated;
        owner.HandleDestroyed -= HandleDestroyed;
        owner.Disposed -= OwnerDisposed;
        owner.HelpRequested -= OwnerHelpRequested;
        owner.VisibleChanged -= OwnerVisibleChanged;
    }
}
