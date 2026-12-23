internal sealed partial class SettingsForm
{
    sealed class TrackedEditor(Func<object> read, Control field, TabPage page)
    {
        public readonly TabPage Page = page;
        public readonly Func<object> Read = read;
        public object Saved = read();
        public bool Changed;
        public readonly string? Description = field.AccessibleDescription;
        public readonly Control Face = field.Parent is WardInputFrame frame ? frame : field;

        public Rectangle MarkerBounds()
        {
            int size = Face.LogicalToDeviceUnits(6);
            int gap = Face.LogicalToDeviceUnits(3);
            int x = field.Name.StartsWith("CategoryLabel.", StringComparison.Ordinal)
                ? Face.Left - gap - size
                : Face.Right + gap;
            return new(x, Face.Top + (Face.Height - size) / 2, size, size);
        }
    }

    readonly Dictionary<Control, TrackedEditor> editors = [];
    Control? searchMatch,
        lastChange;

    void RevealSetting(Control target)
    {
        var page = editors[target].Page;
        tabs.SelectedTab = page;
        ((ScrollableControl)page.Controls[0]).ScrollControlIntoView(target);
        if (target.CanFocus)
            target.Focus();
        HighlightSetting(target);
    }

    void ShowChangeStatus(string message, bool jump = false)
    {
        changeStatus.Text = message;
        changeStatus.LinkArea = new LinkArea(0, jump ? message.Length : 0);
        changeStatus.TabStop = jump;
        changeStatus.AccessibleRole = jump ? AccessibleRole.Link : AccessibleRole.StatusBar;
        if (!jump)
            lastChange = null;
    }

    void JumpToChange()
    {
        var changed = editors.Where(pair => pair.Value.Changed).Select(pair => pair.Key).ToArray();
        if (changed.Length == 0)
            return;
        lastChange = changed[(Array.IndexOf(changed, lastChange) + 1) % changed.Length];
        RevealSetting(lastChange);
    }

    void HighlightSetting(Control? field)
    {
        if (searchMatch == field)
            return;
        var previous = searchMatch;
        searchMatch = field;
        if (previous != null)
            editors[previous].Face.Parent!.Invalidate();
        if (field != null)
            editors[field].Face.Parent!.Invalidate();
    }

    void TrackEditors(Control container, TabPage page)
    {
        foreach (Control field in container.Controls)
        {
            Func<object> read;
            switch (field)
            {
                case WardComboBox combo:
                    read = () => combo.ChosenIndex;
                    combo.ChosenChanged += EditorChanged;
                    break;
                case CheckBox toggle:
                    read = () => toggle.Checked;
                    toggle.CheckedChanged += EditorChanged;
                    break;
                case NumericUpDown number:
                    // Reading Value while the user types would validate and rewrite the text.
                    read = () =>
                        decimal.TryParse(number.Text, out var value)
                            ? Math.Clamp(value, number.Minimum, number.Maximum)
                            : number.Text;
                    number.TextChanged += EditorChanged;
                    number.ValueChanged += EditorChanged;
                    break;
                case TextBox text:
                    read = () => text.Text.Trim();
                    text.TextChanged += EditorChanged;
                    break;
                case WardButton { SwatchColor: not null } color:
                    read = () => color.SwatchColor!.Value.ToArgb();
                    break;
                default:
                    TrackEditors(field, page);
                    continue;
            }
            var editor = new TrackedEditor(read, field, page);
            editors.Add(field, editor);
            var face = editor.Face;
            var margin = face.Margin;
            face.Margin = new(margin.Left, margin.Top, Math.Max(margin.Right, 12), margin.Bottom);
            face.Parent!.Paint += (_, e) =>
            {
                if (field == searchMatch)
                {
                    using var outline = new Pen(AppTheme.Info);
                    e.Graphics.DrawRectangle(outline, Rectangle.Inflate(face.Bounds, 1, 1));
                }
                if (!editor.Changed)
                    return;
                using var brush = new SolidBrush(
                    SystemInformation.HighContrast ? SystemColors.WindowText : AppTheme.Info
                );
                var smoothing = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.FillEllipse(brush, editor.MarkerBounds());
                e.Graphics.SmoothingMode = smoothing;
            };
        }
    }

    void EditorChanged(object? sender, EventArgs e) => UpdateEditor((Control)sender!);

    void UpdateEditor(Control field)
    {
        var editor = editors[field];
        bool changed = !Equals(editor.Read(), editor.Saved);
        if (editor.Changed == changed)
            return;
        editor.Changed = changed;
        field.AccessibleDescription = changed
            ? ("Unsaved change. " + editor.Description).TrimEnd()
            : editor.Description;
        // The antialiased ellipse touches pixels just outside its bounds.
        // Clear those too when an edit is reverted after a tab switch.
        editor.Face.Parent!.Invalidate(Rectangle.Inflate(editor.MarkerBounds(), 1, 1));
        tabs.SetPendingChanges(editor.Page, editors.Values.Any(item => item.Page == editor.Page && item.Changed));
        int count = editors.Values.Count(item => item.Changed);
        ShowChangeStatus(
            count switch
            {
                0 => "",
                1 => "1 unsaved change",
                _ => $"{count} unsaved changes",
            },
            count > 0
        );
        apply.Enabled = count > 0;
    }

    void AcceptEditorValues()
    {
        foreach (var (field, editor) in editors)
        {
            editor.Saved = editor.Read();
            if (editor.Changed)
                UpdateEditor(field);
        }
        ShowChangeStatus("Changes saved");
    }
}
