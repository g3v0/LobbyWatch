namespace LobbyWatch;

/// <summary>Resolve relative listing paths and absolute lobby paths within the configured map root.
/// Resolution does not access the filesystem; fingerprint acquisition separately
/// checks the final open handle path before reading any content.</summary>
public static class LocalMapPaths
{
    public const int MaximumMetadataLength = 2048;

    static bool Device(string component)
    {
        string name = component.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" or "CLOCK$" or "CONIN$" or "CONOUT$"
            || name.Length == 4
                && (name.StartsWith("COM") || name.StartsWith("LPT"))
                && "0123456789¹²³".Contains(name[3]);
    }

    public static string? Resolve(string mapFile, string root)
    {
        root = root.Replace('/', '\\').TrimEnd('\\');
        mapFile = mapFile.Replace('/', '\\');
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal))
            root = root[4..];
        if (root.Length < 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\')
            return null;
        if (mapFile.Length > MaximumMetadataLength || !PathPolicy.IsMap(mapFile))
            return null;
        // GameList advertises Maps/Download/...; GameLobbySetup reports the full
        // local drive path. Neither form permits traversal, devices or aliases.
        bool absolute =
            mapFile.Length >= 3 && char.IsAsciiLetter(mapFile[0]) && mapFile[1] == ':' && mapFile[2] == '\\';
        if (!absolute && !mapFile.StartsWith("Maps\\", StringComparison.OrdinalIgnoreCase))
            return null;
        string components = absolute ? mapFile[3..] : mapFile;
        if (
            components
                .Split('\\')
                .Any(p =>
                    p.Length == 0
                    || p is "." or ".."
                    || p.EndsWith('.')
                    || p.EndsWith(' ')
                    || p.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0
                    || p.Any(char.IsControl)
                    || Device(p)
                )
        )
            return null;
        if (absolute)
            return IsCandidate(mapFile, root) ? mapFile : null;
        int anchor = root.LastIndexOf("\\Maps\\", StringComparison.OrdinalIgnoreCase);
        string prefix;
        if (root.EndsWith("\\Maps", StringComparison.OrdinalIgnoreCase))
            prefix = "Maps\\";
        else
            prefix = anchor >= 0 ? root[(anchor + 1)..] + "\\" : "Maps\\Download\\";
        if (!mapFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        string result = root + "\\" + mapFile[prefix.Length..];
        return IsCandidate(result, root) ? result : null;
    }

    public static string? ResolveSelectedFile(string folder, string fileName, string root)
    {
        try
        {
            if (
                fileName.Length == 0
                || fileName.Contains("..", StringComparison.Ordinal)
                || fileName.IndexOfAny(['/', '\\', ':']) >= 0
                || !Path.IsPathFullyQualified(folder)
            )
                return null;
            string? resolved = Resolve(Path.Combine(folder, fileName), Path.GetFullPath(root));
            if (resolved == null)
                return null;
            string path = Path.GetFullPath(resolved);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return null;
            for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
                    return null;
            return path;
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static bool IsCandidate(string path, string root)
    {
        try
        {
            return PathPolicy.IsMap(path)
                && !path.Replace('/', '\\').Split('\\').Any(Device)
                && PathPolicy.IsWithin(path, root);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }
}
