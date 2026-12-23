using System.Diagnostics;
using LobbyWatch;

internal sealed partial class MainForm
{
    void ShowSources() => OpenWorkspace(WorkspaceId.Sources, CreateSources);

    void ShowCatalog() => OpenWorkspace(WorkspaceId.Catalog, CreateCatalog);

    void RefreshCatalogPages(bool busyOnly = false)
    {
        openSettings?.RefreshDefinitions();
        foreach (var page in workspaces.Values.OfType<CatalogWorkspace>().Where(p => p.Visible && !p.IsDisposed))
            if (!busyOnly || page.Name == "CatalogUpdates")
                page.Reload(null);
    }

    void OpenCatalogLink(IWin32Window owner, string url, bool community = false, string? expected = null)
    {
        if (!MapCatalogs.CanOpen(url))
            return;
        var uri = new Uri(url);
        if (!community && HiveMapBrowser.Supports(uri))
        {
            using var browser = new HiveMapBrowser(
                uri,
                new(catalog, official, scanner.RulesVersion),
                new(settings.MapsFolder, [], []),
                expected is { Length: 64 } ? expected : null
            );
            browser.ShowDialog(owner);
            if (browser.CatalogChanged)
                CatalogsChanged();
            if (browser.InstalledHash != null)
            {
                status.Text =
                    (browser.InstalledFromHive ? "Added map trusted from Hive to " : "Added verified map to ")
                    + settings.MapsFolder;
                RefreshCatalogPages();
            }
            return;
        }
        if (
            community
            && MessageBox.Show(
                owner,
                $"This link comes from a community list. Open {uri.IdnHost} in your browser?\n\n{uri.AbsoluteUri}",
                "Community link",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question
            ) != DialogResult.OK
        )
            return;
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    void ImportPersonal(Form owner)
    {
        using var file = new OpenFileDialog { Filter = "Catalog JSON|*.json" };
        if (file.ShowDialog(owner) != DialogResult.OK)
            return;
        if (new FileInfo(file.FileName).Length > 16 * 1024 * 1024)
            throw new IOException("Catalog is too large");
        var imported = LobbyWatch.Json.Read<CatalogDocument>(File.ReadAllText(file.FileName));
        if (imported.SchemaVersion != 1 || imported.Entries is not { Count: <= 10000 })
            throw new InvalidDataException("Unsupported catalog");
        foreach (var entry in imported.Entries)
            Catalog.Validate(entry);
        if (
            MessageBox.Show(
                owner,
                $"Add {imported.Entries.Count} decisions to My catalog? Matching SHA-256 and classification pairs will be replaced. Only import decisions you have reviewed.",
                "Import personal decisions",
                MessageBoxButtons.OKCancel
            ) != DialogResult.OK
        )
            return;
        catalog.Import(imported);
        CatalogsChanged();
    }

    void ExportPersonal(Form owner)
    {
        using var file = new SaveFileDialog { Filter = "Catalog JSON|*.json", FileName = "map-catalog.json" };
        if (file.ShowDialog(owner) == DialogResult.OK)
            File.WriteAllText(file.FileName, LobbyWatch.Json.Write(new CatalogDocument(1, catalog.Entries())));
    }
}
