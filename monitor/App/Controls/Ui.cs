using System.ComponentModel;
using System.Runtime.CompilerServices;

/// <summary>
/// Helpers for code that redraws on a timer. Such code runs every second
/// whether or not anything happened, so every write it makes must be a no-op
/// when the value has not changed.
/// </summary>
internal static class Ui
{
    // The native sort triangle is nearly black on the dark header. Keep
    // SortGlyphDirection for accessibility and draw both cues in theme.
    public static void ShowSortHeaders(this DataGridView grid) =>
        grid.CellPainting += (_, e) =>
        {
            if (
                e.RowIndex != -1
                || e.ColumnIndex < 0
                || grid.Columns[e.ColumnIndex].SortMode != DataGridViewColumnSortMode.Programmatic
            )
                return;
            e.PaintBackground(e.ClipBounds, true);
            var direction = grid.Columns[e.ColumnIndex].HeaderCell.SortGlyphDirection;
            bool activeSort = direction != SortOrder.None;
            string arrow = activeSort
                ? direction == SortOrder.Descending
                    ? "↓"
                    : "↑"
                : "↕";
            var bounds = Rectangle.Inflate(e.CellBounds, -grid.ColumnHeadersDefaultCellStyle.Padding.Left, 0);
            TextRenderer.DrawText(
                e.Graphics!,
                $"{grid.Columns[e.ColumnIndex].HeaderText}  {arrow}",
                AppTheme.Strong,
                bounds,
                activeSort ? AppTheme.Info : AppTheme.Muted,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix
            );
            e.Handled = true;
        };

    static readonly ConditionalWeakTable<Control, object> requested = new();

    /// <summary>
    /// Shows or hides a control, doing nothing when that was already asked for.
    /// Plain <c>control.Visible = true</c> is not safe to repeat:
    /// <see cref="Control.Visible"/> reads false whenever any ancestor is hidden,
    /// so on a page that is not currently showing the assignment is applied
    /// again on every refresh, raising VisibleChanged and a layout each time.
    /// </summary>
    public static void SetVisible(this Control control, bool visible)
    {
        if (requested.TryGetValue(control, out var last) && (bool)last == visible)
            return;
        requested.AddOrUpdate(control, visible);
        control.Visible = visible;
    }

    /// <summary>
    /// Brings a table up to date by editing its bound list in place: rows that
    /// are gone are removed, new ones are inserted where they belong, changed
    /// ones are replaced, and everything else is left alone.
    /// <para>
    /// Replacing the data source redraws every row and loses the current selection and scroll position.
    /// </para>
    /// The selected row and the row at the top of the view stay where they are,
    /// identified by <paramref name="key"/> rather than by position.
    /// <paramref name="select"/> names a row to move the selection to instead.
    /// Returns whether anything changed.
    /// </summary>
    public static bool SyncRows<T>(
        this DataGridView grid,
        BindingList<T> shown,
        IReadOnlyList<T> next,
        Func<T, object> key,
        object? select = null
    )
        where T : notnull
    {
        int Find(object? wanted) => FindRow(shown, key, wanted);
        void Select(int row)
        {
            if (row >= 0 && row < grid.Rows.Count && grid.CurrentCellAddress.Y != row)
                grid.CurrentCell = grid.Rows[row].Cells[
                    grid.Columns.GetFirstColumn(DataGridViewElementStates.Visible)?.Index ?? 0
                ];
        }
        if (!ReferenceEquals(grid.DataSource, shown))
            grid.DataSource = shown;
        if (shown.SequenceEqual(next))
        {
            Select(Find(select));
            return false;
        }
        object? KeyAt(int row) => row >= 0 && row < shown.Count ? key(shown[row]) : null;
        object? selected = KeyAt(grid.CurrentCellAddress.Y);
        int first = grid.FirstDisplayedScrollingRowIndex,
            horizontal = grid.HorizontalScrollingOffset;
        // Scrolled to the top means "show me the newest", so new rows may appear
        // there. Anywhere else, the row being read stays put.
        object? top = first > 0 ? KeyAt(first) : null;
        var wanted = next.Select(key).ToHashSet();

        if (ShouldReset(shown, next, key, wanted))
            ResetRows(shown, next);
        else
            ReconcileRows(shown, next, key, wanted);
        int target = Find(select);
        Select(target >= 0 ? target : Find(selected));
        int topRow = Find(top);
        if (topRow >= 0 && grid.FirstDisplayedScrollingRowIndex != topRow && grid.Rows[topRow].Visible)
            grid.FirstDisplayedScrollingRowIndex = topRow;
        if (grid.HorizontalScrollingOffset != horizontal)
            grid.HorizontalScrollingOffset = horizontal;
        return true;
    }

    static int FindRow<T>(BindingList<T> rows, Func<T, object> key, object? wanted, int start = 0)
    {
        if (wanted == null)
            return -1;
        for (int i = start; i < rows.Count; i++)
            if (Equals(key(rows[i]), wanted))
                return i;
        return -1;
    }

    static bool ShouldReset<T>(BindingList<T> shown, IReadOnlyList<T> next, Func<T, object> key, HashSet<object> wanted)
    {
        int kept = shown.Count(item => wanted.Contains(key(item)));
        if (kept * 2 < Math.Max(shown.Count, next.Count))
            return true;
        if (kept < 128)
            return false;

        // A sort retains every key. Cap the number of linear moves even when overlap is high.
        // Compare retained keys in order so a single new first row remains incremental.
        var previous = shown.Select(key).ToHashSet();
        var retained = shown.Select(key).Where(wanted.Contains);
        return retained
                .Zip(next.Select(key).Where(previous.Contains))
                .Where(pair => !Equals(pair.First, pair.Second))
                .Take(64)
                .Count() == 64;
    }

    static void ResetRows<T>(BindingList<T> shown, IReadOnlyList<T> next)
    {
        shown.RaiseListChangedEvents = false;

        try
        {
            shown.Clear();
            foreach (var item in next)
                shown.Add(item);
        }
        finally
        {
            shown.RaiseListChangedEvents = true;
        }
        shown.ResetBindings();
    }

    static void ReconcileRows<T>(
        BindingList<T> shown,
        IReadOnlyList<T> next,
        Func<T, object> key,
        HashSet<object> wanted
    )
    {
        for (int i = shown.Count - 1; i >= 0; i--)
            if (!wanted.Contains(key(shown[i])))
                shown.RemoveAt(i);
        for (int i = 0; i < next.Count; i++)
        {
            object id = key(next[i]);
            if (i < shown.Count && Equals(key(shown[i]), id))
            {
                if (!Equals(shown[i], next[i]))
                    shown[i] = next[i];
                continue;
            }
            // Out of place: take it from further down if it is there, then put it here.

            int existing = FindRow(shown, key, id, i + 1);
            if (existing >= 0)
                shown.RemoveAt(existing);
            shown.Insert(i, next[i]);
        }
        while (shown.Count > next.Count)
            shown.RemoveAt(shown.Count - 1);
    }
}
