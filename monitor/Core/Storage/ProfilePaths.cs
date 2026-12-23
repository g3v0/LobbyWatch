namespace LobbyWatch;

public static class ProfilePaths
{
    const string FolderName = "LobbyWatch";
    internal const string PreviousFolderName = "WC3MapInspector";
    static string LocalData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string State => Path.Combine(LocalData, FolderName);

    static string Writer(string name) => @"Local\" + name + "-" + Environment.UserName;

    public static string InstanceMutex => Writer(FolderName);

    // Only normal startup or a CLI operation on the shared profile may move it.
    // Previews and fixture windows never access a real profile.
    public static void MigrateIfNeeded() => MigrateIfNeeded(LocalData, Writer(PreviousFolderName));

    internal static void MigrateIfNeeded(string parent, string previousWriter)
    {
        if (!Path.IsPathFullyQualified(parent))
            throw new IOException("Windows could not locate your local application data.");
        string destination = Path.Combine(parent, FolderName);
        if (IsProfile(destination))
            return;
        string previous = Path.Combine(parent, PreviousFolderName);
        if (!IsProfile(previous))
            return;

        // An open older build owns this named object. Never move a live database.
        using var guard = new Mutex(false, previousWriter, out bool available);
        if (!available)
            throw new IOException("Close the earlier version from the tray and try again.");
        // A same-parent rename preserves the entire profile, including SQLite sidecars.
        // It fails without replacing anything if another writer created the destination.
        Directory.Move(previous, destination);
    }

    static bool IsProfile(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("The profile path must be a regular folder.");
        return true;
    }
}
