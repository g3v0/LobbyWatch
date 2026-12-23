using LobbyWatch;

internal sealed partial class WardEvidence
{
    readonly List<WardButton> fileToggles = [];
    readonly HashSet<string> expandedPaths = new(StringComparer.OrdinalIgnoreCase);

    // A full-width filename leaves space for the version and extension on the monitor tab.
    bool StackFiles(int width) => width < LogicalToDeviceUnits(520);

    (Rectangle File, Rectangle Reason, Rectangle Comparison) NamesakeColumns(int width)
    {
        int edge = LogicalToDeviceUnits(26),
            gap = LogicalToDeviceUnits(6);
        int left = Pad + edge + gap,
            right = Pad + width - edge - gap;
        int space = Math.Max(1, right - left);
        if (StackFiles(width))
        {
            var line = new Rectangle(left, 0, space, 0);
            return (line, line, line);
        }
        int name = (int)(space * .42);
        int reason = Math.Max(Measure("Why listed", AppTheme.ChipFont) + 2 * gap, (int)(space * .22));
        int comparison = left + name + reason;
        return (
            new(left, 0, Math.Max(1, name - gap), 0),
            new(left + name, 0, Math.Max(0, reason - gap), 0),
            new(comparison, 0, Math.Max(1, right - comparison), 0)
        );
    }

    int NamesakeHeader(int width, int y)
    {
        if (StackFiles(width))
            return y;
        var columns = NamesakeColumns(width);
        int height = AppTheme.ChipFont.Height + LogicalToDeviceUnits(10);
        var band = new Rectangle(Pad, y, width, height);
        items.Add((band, g =>
            {
                using var fill = new SolidBrush(AppTheme.Rail);
                g.FillRectangle(fill, band);
                void Label(string text, Rectangle column) =>
                    TextRenderer.DrawText(
                        g,
                        text,
                        AppTheme.ChipFont,
                        new Rectangle(column.Left, band.Top, column.Width, height),
                        AppTheme.Info,
                        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter
                    );
                Label("File", columns.File);
                Label("Why listed", columns.Reason);
                Label("Comparison", columns.Comparison);
            }));
        return band.Bottom;
    }

    int NamesakeRow(EvidenceFile file, int width, int y, int index, ref int pathIndex, ref int tabIndex)
    {
        var columns = NamesakeColumns(width);
        int edge = LogicalToDeviceUnits(26),
            pad = LogicalToDeviceUnits(7);
        int first = items.Count,
            top = y + pad;
        int Cell(Rectangle column, int start, string text, Font font, Color ink)
        {
            if (text.Length == 0)
                return start;
            foreach (string line in Wrap(text, font, column.Width))
            {
                var box = new Rectangle(column.X, start, column.Width, font.Height + 2);
                items.Add(
                    (box, g =>
                        TextRenderer.DrawText(
                            g,
                            line,
                            font,
                            box,
                            ink,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                        )
                    )
                );
                start = box.Bottom;
            }
            return start;
        }

        string leaf = MapFileNames.Leaf(file.Path);
        int nameEnd = Cell(columns.File, top, leaf, AppTheme.ChipFont, AppTheme.Ink);
        // The verdict belongs to this path, even when several files have the same name.
        if (file.Standing.Length > 0)
        {
            var ink = file.StandingArgb == 0 ? AppTheme.Muted : Color.FromArgb(file.StandingArgb);
            nameEnd += LogicalToDeviceUnits(4);
            if (WardChip.Width(file.Standing, file.StandingIcon, DeviceDpi, compact: true) <= columns.File.Width)
            {
                var badge = new Rectangle(
                    columns.File.X,
                    nameEnd,
                    columns.File.Width,
                    WardChip.Height(DeviceDpi, compact: true)
                );
                items.Add(
                    (badge, g =>
                        WardChip.Draw(g, badge, file.Standing, file.StandingIcon, ink, DeviceDpi, compact: true)
                    )
                );
                nameEnd = badge.Bottom;
            }
            else
            {
                int size = LogicalToDeviceUnits(14),
                    gap = LogicalToDeviceUnits(5);
                var icon = new Rectangle(columns.File.X, nameEnd, size, size);
                items.Add((icon, g => WardPaint.Icon(g, file.StandingIcon, icon, ink)));
                nameEnd = Cell(
                    new(icon.Right + gap, 0, Math.Max(1, columns.File.Width - size - gap), 0),
                    nameEnd,
                    file.Standing,
                    AppTheme.ChipFont,
                    WardChip.Ink(ink)
                );
            }
        }
        if (file.FolderHint.Length > 0)
            nameEnd = Cell(
                columns.File,
                nameEnd + LogicalToDeviceUnits(3),
                "Folder · " + file.FolderHint,
                AppTheme.Small,
                AppTheme.Muted
            );
        bool stack = StackFiles(width);
        int resultEnd = Cell(
            columns.Comparison,
            stack ? nameEnd + 3 : top,
            file.Relation,
            AppTheme.Small,
            AppTheme.Ink
        );
        if (!stack)
            resultEnd = Math.Max(resultEnd, Cell(columns.Reason, top, file.WhyListed, AppTheme.Small, AppTheme.Muted));
        else if (file.WhyListed.Length > 0)
            resultEnd = Cell(
                columns.Reason,
                resultEnd + 2,
                "Why listed · " + file.WhyListed,
                AppTheme.Small,
                AppTheme.Muted
            );
        int bottom = Math.Max(top + edge, Math.Max(nameEnd, resultEnd)) + pad;
        var row = new Rectangle(Pad, y, width, bottom - y);
        items.Insert(first, (row, g =>
            {
                using var fill = new SolidBrush(index % 2 == 0 ? AppTheme.Inset : AppTheme.Rail);
                using var rule = new Pen(AppTheme.Border);
                g.FillRectangle(fill, row);
                g.DrawLine(rule, row.Left, row.Bottom - 1, row.Right - 1, row.Bottom - 1);
            }));

        FileActions(file, index, "ToggleNamesakeDetails", Pad, top, width, ref pathIndex, ref tabIndex);
        return bottom;
    }

    void FileActions(
        EvidenceFile file,
        int index,
        string name,
        int left,
        int top,
        int width,
        ref int pathIndex,
        ref int tabIndex
    )
    {
        int edge = LogicalToDeviceUnits(26);
        if (index == fileToggles.Count)
        {
            var button = ValueButton(name, WardIcon.ChevronRight);
            button.Click += (_, _) =>
            {
                if (button.Tag is not string path)
                    return;
                if (!expandedPaths.Add(path))
                    expandedPaths.Remove(path);
                Arrange();
                Invalidate();
            };
            fileToggles.Add(button);
        }
        var toggle = fileToggles[index];
        bool open = expandedPaths.Contains(file.Path);
        toggle.Name = name;
        toggle.Tag = file.Path;
        toggle.Symbol = open ? WardIcon.ChevronDown : WardIcon.ChevronRight;
        toggle.AccessibleName = $"{(open ? "Hide" : "Show")} file details for {MapFileNames.Leaf(file.Path)}";
        if (file.FolderHint.Length > 0)
            toggle.AccessibleName += " in " + file.FolderHint;
        if (name == "ToggleNamesakeDetails" && file.Standing.Length > 0)
            toggle.AccessibleName += ", " + file.Standing;
        ControlHelp.Set(toggle, toggle.AccessibleName, FilePlainText(file));
        toggle.TabIndex = tabIndex++;
        toggle.Bounds = new(left, top, edge, edge);
        toggle.Invalidate();
        if (Path.IsPathFullyQualified(file.Path))
            PlacePathButton(pathIndex++, tabIndex++, file.Path, new(left + width - edge, top, edge, edge));
    }
}
