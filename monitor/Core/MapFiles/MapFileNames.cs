using System.Text.RegularExpressions;

namespace LobbyWatch;

/// <summary>
/// The one place that knows how a map's file name is read. Warcraft III saves a
/// downloaded map as "name~1.w3x" when "name.w3x" already exists with other
/// contents, so the name a host or publisher gave is the name without that suffix.
/// A name is a claim, never an identity: only a hash says which file it is.
/// </summary>
public static partial class MapFileNames
{
    [GeneratedRegex(@"~\d{1,3}(?=\.[^.]+$)", RegexOptions.CultureInvariant)]
    private static partial Regex SavedCopy();

    /// <summary>The file name of a listing path ("Maps/Download/x.w3x") or a local path.</summary>
    public static string Leaf(string? path)
    {
        string value = (path ?? "").Replace('/', '\\');
        return value[(value.LastIndexOf('\\') + 1)..];
    }

    /// <summary>The name the map was released under: the leaf without Warcraft's "~N".</summary>
    public static string Released(string? path) => SavedCopy().Replace(Leaf(path), "");

    // Only for a file already matched by hash. Browser and Explorer suffixes must
    // never change how a lobby name or an unverified file claims a release.
    [GeneratedRegex(
        @"\A(?:~[0-9]+| ?\([0-9]+\)| ?\[[0-9]+\]| - Copy)+\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex CopySuffix();

    public static bool IsCopyOf(string path, string original)
    {
        string leaf = Leaf(path);
        if (
            original != Leaf(original)
            || !PathPolicy.IsMap(original)
            || !Path.GetExtension(leaf).Equals(Path.GetExtension(original), StringComparison.OrdinalIgnoreCase)
        )
            return false;
        string name = Path.GetFileNameWithoutExtension(original);
        string copy = Path.GetFileNameWithoutExtension(leaf);
        return name.Length > 0
            && copy.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && CopySuffix().IsMatch(copy.AsSpan(name.Length));
    }

    public static bool SameRelease(string? a, string? b) =>
        Released(a).Length > 0 && Released(a).Equals(Released(b), StringComparison.OrdinalIgnoreCase);
}
