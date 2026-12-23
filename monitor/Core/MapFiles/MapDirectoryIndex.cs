using System.Threading.Channels;

namespace LobbyWatch;

// Monitor only previously verified paths. Folder discovery and hashing belong
// to an explicit library action or to the bounded live lobby check.
public sealed class MapDirectoryIndex(Catalog catalog, string root)
{
    readonly object gate = new();
    readonly HashSet<string> changes = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> parents = new(StringComparer.OrdinalIgnoreCase);
    readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    bool validateKnown = true;

    public void Changed(string? path, bool mayContainMaps = true)
    {
        lock (gate)
        {
            if (path == null || changes.Count + parents.Count >= 4096)
                validateKnown = true;
            else
            {
                if (mayContainMaps)
                    parents.Add(path);
                if (LocalMapPaths.IsCandidate(path, root))
                    changes.Add(path);
                else if (!mayContainMaps)
                    return;
            }
        }
        wake.Writer.TryWrite(true);
    }

    public async Task Run(CancellationToken token)
    {
        do
        {
            string[] dirty;
            HashSet<string> moved;
            bool enumerate;
            lock (gate)
            {
                dirty = changes.ToArray();
                changes.Clear();
                moved = new(parents, parents.Comparer);
                parents.Clear();
                enumerate = validateKnown;
                validateKnown = false;
            }
            foreach (string path in dirty)
            {
                token.ThrowIfCancellationRequested();
                ValidatePath(path);
            }
            if (enumerate)
                ValidateKnown(token);
            else if (moved.Count > 0)
            {
                // A directory can contain dots or even end in a map extension.
                foreach (var file in catalog.IndexedPaths())
                {
                    token.ThrowIfCancellationRequested();
                    if (!LocalMapPaths.IsCandidate(file, root))
                        continue;
                    for (
                        string? parent = Path.GetDirectoryName(file);
                        parent != null;
                        parent = Path.GetDirectoryName(parent)
                    )
                        if (moved.Contains(parent))
                        {
                            ValidatePath(file);
                            break;
                        }
                }
            }
        } while (await wake.Reader.ReadAsync(token).ConfigureAwait(false));
    }

    internal void ValidateKnown(CancellationToken token)
    {
        foreach (string path in catalog.IndexedPaths())
        {
            token.ThrowIfCancellationRequested();
            if (LocalMapPaths.IsCandidate(path, root))
                ValidatePath(path);
        }
    }

    void ValidatePath(string path)
    {
        var prior = catalog.Location(path);
        var metadata = catalog.InventoryAt(path);
        if (prior == null && metadata == null)
            return;
        FileStamp? current = null;
        try
        {
            current = Fingerprints.ReadStamp(path, out _, root, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        if (prior != null && (current == null || !Fingerprints.Matches(prior, current)))
            catalog.ForgetLocation(prior);
        if (metadata != null && (current == null || current.ChangeTicks <= 0 || current != metadata.Stamp))
            catalog.ForgetInventory(metadata);
    }
}
