using System.Runtime.InteropServices;

internal static class ExplorerSelection
{
    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName(
        string name,
        nint bindingContext,
        out nint item,
        uint attributes,
        out uint returnedAttributes
    );

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHOpenFolderAndSelectItems(nint item, uint count, nint children, uint flags);

    // A single absolute item with zero children selects the file in its parent.
    internal static bool TrySelect(string path) =>
        TrySelect(path, item => SHOpenFolderAndSelectItems(item, 0, 0, 0) >= 0);

    internal static bool TrySelect(string path, Func<nint, bool> select)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            return false;
        Application.OleRequired();
        int parsed = SHParseDisplayName(path, 0, out var item, 0, out _);
        try
        {
            return parsed >= 0 && item != 0 && select(item);
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
        }
    }
}
