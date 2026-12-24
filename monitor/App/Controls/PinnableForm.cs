using System.Runtime.InteropServices;

/// <summary>Places a window in its chosen z-order band without changing keyboard focus.</summary>
internal class PinnableForm : Form
{
    bool pinned;

    internal void SetPinned(bool value)
    {
        if (pinned == value)
            return;
        pinned = value;
        if (IsHandleCreated)
            Place(value ? -1 : -2); // HWND_TOPMOST / HWND_NOTOPMOST
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            if (pinned)
                p.ExStyle |= 0x0008;
            return p;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        WardText.ClearCache();
        base.OnDpiChanged(e);
    }

    internal void RaiseWithoutActivation() => Place(pinned ? -1 : 0); // Top of the chosen band.

    void Place(nint after) => SetWindowPos(Handle, after, 0, 0, 0, 0, 0x0213); // NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
