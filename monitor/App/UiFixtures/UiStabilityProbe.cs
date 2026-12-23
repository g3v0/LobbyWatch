using System.Diagnostics;

/// <summary>
/// Records every visible change to a control tree: text, visibility, enabled
/// state, position, size, repaint requests, rebinding and closed drop-downs.
/// A refresh that runs while nothing has happened must leave this empty.
/// Otherwise the screen flickers and open drop-downs, selections or edits are
/// lost every time the timer fires.
/// </summary>
internal sealed class UiStabilityProbe : IDisposable
{
    readonly List<string> changes = [];
    readonly List<Action> unhook = [];
    readonly Func<string>? refreshContext;
    readonly Stopwatch? elapsed;

    public sealed record DrawingEvent(
        string Control,
        string Region,
        long ElapsedMs,
        string RefreshContext,
        string[] Frames
    );

    public DrawingEvent? FirstInvalidation { get; private set; }
    public DrawingEvent? FirstPaint { get; private set; }
    public IReadOnlyList<string> Changes => changes;
    public int ChangeCount { get; private set; }

    public void Clear()
    {
        changes.Clear();
        ChangeCount = 0;
        FirstInvalidation = FirstPaint = null;
        elapsed?.Restart();
    }

    public UiStabilityProbe(params Control[] roots)
    {
        foreach (var root in roots)
            Hook(root);
    }

    // Used only for a measured HUD interval. An invalidation can be synchronous
    // with Render, while Windows may deliver the corresponding paint later.
    public UiStabilityProbe(Control root, Func<string> refreshContext)
    {
        this.refreshContext = refreshContext;
        elapsed = Stopwatch.StartNew();
        Hook(root);
    }

    DrawingEvent Capture(Control control, Rectangle region)
    {
        long milliseconds = elapsed!.ElapsedMilliseconds;
        string context = refreshContext!();
        var frames = new StackTrace(false)
            .GetFrames()
            .Select(frame => frame.GetMethod())
            .Where(method =>
                method?.DeclaringType is { } type
                && type != typeof(UiStabilityProbe)
                && type.DeclaringType != typeof(UiStabilityProbe)
            )
            .Take(24)
            .Select(method => $"{method!.DeclaringType!.Name}.{method.Name}")
            .ToArray();
        return new(Describe(control), region.ToString(), milliseconds, context, frames);
    }

    static string Describe(Control control)
    {
        static string NameOf(Control item) => item.Name.Length > 0 ? item.Name : item.GetType().Name;
        string name = NameOf(control);
        return control.Parent is { } parent ? NameOf(parent) + "/" + name : name;
    }

    static string Short(string text) =>
        text.Length > 60 ? text[..60].ReplaceLineEndings(" ") + "…" : text.ReplaceLineEndings(" ");

    void Note(Control control, string what)
    {
        ChangeCount++;
        // A cap keeps a runaway refresh from producing an unreadable report.
        if (changes.Count < 400)
            changes.Add(Describe(control) + ": " + what);
    }

    void Hook(Control control)
    {
        EventHandler text = (_, _) => Note(control, "text → \"" + Short(control.Text) + "\"");
        EventHandler visible = (_, _) => Note(control, "visible → " + control.Visible);
        EventHandler enabled = (_, _) => Note(control, "enabled → " + control.Enabled);
        EventHandler moved = (_, _) => Note(control, "moved → " + control.Location);
        EventHandler sized = (_, _) => Note(control, "resized → " + control.Size);
        InvalidateEventHandler repaint = (_, e) =>
        {
            Note(control, "repaint requested");
            if (refreshContext != null)
                FirstInvalidation ??= Capture(control, e.InvalidRect);
        };
        if (refreshContext != null)
        {
            PaintEventHandler paint = (_, e) =>
            {
                Note(control, "painted");
                FirstPaint ??= Capture(control, e.ClipRectangle);
            };
            control.Paint += paint;
            unhook.Add(() => control.Paint -= paint);
        }
        ControlEventHandler added = (_, e) =>
        {
            Note(control, "child added: " + Describe(e.Control!));
            Hook(e.Control!);
        };
        ControlEventHandler removed = (_, e) => Note(control, "child removed: " + Describe(e.Control!));
        control.TextChanged += text;
        control.VisibleChanged += visible;
        control.EnabledChanged += enabled;
        control.LocationChanged += moved;
        control.SizeChanged += sized;
        control.Invalidated += repaint;
        control.ControlAdded += added;
        control.ControlRemoved += removed;
        unhook.Add(() =>
        {
            control.TextChanged -= text;
            control.VisibleChanged -= visible;
            control.EnabledChanged -= enabled;
            control.LocationChanged -= moved;
            control.SizeChanged -= sized;
            control.Invalidated -= repaint;
            control.ControlAdded -= added;
            control.ControlRemoved -= removed;
        });
        if (control is DataGridView grid)
        {
            EventHandler source = (_, _) => Note(control, "data source replaced");
            DataGridViewBindingCompleteEventHandler bound = (_, e) =>
                Note(control, "rebound (" + e.ListChangedType + ")");
            grid.DataSourceChanged += source;
            grid.DataBindingComplete += bound;
            unhook.Add(() =>
            {
                grid.DataSourceChanged -= source;
                grid.DataBindingComplete -= bound;
            });
        }
        if (control is ComboBox combo)
        {
            EventHandler closed = (_, _) => Note(control, "drop-down closed");
            combo.DropDownClosed += closed;
            unhook.Add(() => combo.DropDownClosed -= closed);
        }
        foreach (Control child in control.Controls)
            Hook(child);
    }

    public void Dispose()
    {
        foreach (var action in unhook)
            action();
        unhook.Clear();
    }
}
