// Each tab owns its column widths. Only user-sized columns are saved, in 96-DPI units.
internal static class PlayerGridColumns
{
    internal static void Configure(
        DataGridView grid,
        IReadOnlyDictionary<string, int>? saved,
        Action<string, int>? save,
        params (string Heading, string Property, int PreferredWidth)[] definitions
    )
    {
        AppTheme.Grid(grid);
        grid.AllowUserToResizeColumns = true;
        grid.ScrollBars = ScrollBars.Both;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.AdvancedColumnHeadersBorderStyle.Right = DataGridViewAdvancedCellBorderStyle.Single;

        var custom = new Dictionary<string, int>();
        string Key(string property) => grid.Name + "." + property;
        foreach (var (heading, property, _) in definitions)
        {
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = heading,
                Name = property,
                DataPropertyName = property,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Resizable = DataGridViewTriState.True,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            grid.Columns.Add(column);
            if (saved != null && saved.TryGetValue(Key(property), out int width) && width > 0)
                custom[property] = width;
        }

        bool arranging = false,
            scaling = false;
        void Fit()
        {
            if (arranging || scaling || grid.IsDisposed || grid.Disposing)
                return;
            arranging = true;
            try
            {
                int used = 0;
                foreach (var (_, property, preferred) in definitions)
                {
                    var column = grid.Columns[property]!;
                    column.MinimumWidth = grid.LogicalToDeviceUnits(property == "BattleTag" ? 84 : 40);
                    int width = custom.TryGetValue(property, out int chosen)
                        ? grid.LogicalToDeviceUnits(Math.Clamp(chosen, 1, 4000))
                        : Math.Max(
                            grid.LogicalToDeviceUnits(preferred),
                            column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, true)
                        );
                    if (property == "BattleTag" && !custom.ContainsKey(property))
                        continue;
                    column.Width = Math.Max(width, column.MinimumWidth);
                    if (column.Visible && property != "BattleTag")
                        used += column.Width;
                }
                // Before the name column is dragged, it takes spare space as the window changes size.
                if (!custom.ContainsKey("BattleTag"))
                {
                    int available = grid.ClientSize.Width - used - SystemInformation.VerticalScrollBarWidth;
                    grid.Columns["BattleTag"]!.Width = Math.Max(
                        grid.LogicalToDeviceUnits(definitions[0].PreferredWidth),
                        available
                    );
                }
            }
            finally
            {
                arranging = false;
            }
        }
        grid.SizeChanged += (_, _) => Fit();
        grid.DpiChangedBeforeParent += (_, _) => scaling = true;
        grid.DpiChangedAfterParent += (_, _) =>
        {
            scaling = false;
            Fit();
        };
        grid.ColumnStateChanged += (_, e) =>
        {
            if (e.StateChanged == DataGridViewElementStates.Visible)
                Fit();
        };
        Fit();
        grid.ColumnWidthChanged += (_, e) =>
        {
            if (arranging || scaling || e.Column == null || !grid.IsHandleCreated || !grid.Visible)
                return;
            string property = e.Column.DataPropertyName;
            int width = Math.Clamp((int)Math.Round(e.Column.Width * 96.0 / grid.DeviceDpi), 1, 4000);
            if (custom.TryGetValue(property, out int old) && old == width)
                return;
            custom[property] = width;
            save?.Invoke(Key(property), width);
        };
    }
}
