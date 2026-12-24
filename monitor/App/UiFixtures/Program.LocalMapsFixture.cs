using System.Net.Http;
using System.Text;
using LobbyWatch;

internal sealed partial class MapReviewForm
{
    // The disposable walkthrough supplies a file in place of the Windows file picker.
    internal Task CheckSampleDownload(string path) => Act(recheckOnly: true, import: path);

    internal Task CheckSampleBatch(string[] paths) => Act(imports: paths);

    internal void DiagnosticShortcut(Keys keys) => OnKeyDown(new(keys));
}

internal static partial class Program
{
    sealed class SampleMapServer(Dictionary<string, byte[]> maps) : HttpMessageHandler
    {
        internal int Requests;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Requests++;
            return Task.FromResult(
                new HttpResponseMessage { Content = new ByteArrayContent(maps[request.RequestUri!.AbsoluteUri]) }
            );
        }
    }

    static async Task CaptureCleanupBatch(MainForm host, string state, Func<Form, string, Task> shot, bool copy)
    {
        string sample = Directory.CreateDirectory(Path.Combine(state, copy ? "batch-copy" : "batch")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(sample, "Maps")).FullName;
        const string reforged = "https://github.com/dbz-tribute-reforged/dbz-tribute-reforged/releases";
        var maps = new Dictionary<string, byte[]>();
        var releases = new List<OfficialRelease>();
        string Name(int n) => n < 7 ? $"Legion_TD_11.{n}_Team_OZE.w3x" : $"Tribute_Reforged_11.{n}.w3x";
        string Saved(int n) => Path.Combine(sample, Name(n));
        string Target(int n) => Path.Combine(root, Name(n));
        for (int n = 3; n <= 8; n++)
        {
            string title = n < 7 ? $"Legion TD 11.{n}" : $"DBZ Tribute Reforged 11.{n}";
            WriteLocalMap(Saved(n), title, minimap: true);
            WriteLocalMap(Target(n), title);
            if (n <= 4)
                File.Copy(Saved(n), Path.ChangeExtension(Target(n), null) + "~1.w3x");
            string page = n < 7 ? OfficialSources.LegionPage : reforged;
            string url = page + $"/download/v11.{n}/" + Name(n);
            maps.Add(url, File.ReadAllBytes(Saved(n)));
            releases.Add(
                new(
                    Name(n),
                    $"11.{n}",
                    (await Fingerprints.Hash(Saved(n))).Sha256,
                    page + $"/tag/v11.{n}",
                    url,
                    n,
                    DateTime.UtcNow,
                    false
                )
            );
        }
        foreach (var group in releases.GroupBy(r => r.Source.StartsWith(reforged, StringComparison.Ordinal)))
            File.WriteAllText(
                Path.Combine(sample, group.Key ? "dbz-tribute-reforged-sources.json" : "official-sources.json"),
                Json.Write(new OfficialSnapshot(DateTime.UtcNow, group.ToList()))
            );
        var server = new SampleMapServer(maps);
        using var client = new HttpClient(server);
        using var sources = new OfficialSources(sample, client);
        using var catalog = new Catalog(Path.Combine(sample, "batch.sqlite"));
        new MapCatalogs(sample, catalog, sources).Enable(MapCatalogs.Signed, false);
        string extra = Path.Combine(root, "Training 1.w3x");
        WriteLocalMap(extra, "Training");
        for (int i = 2; i <= 5; i++)
            File.Copy(extra, Path.Combine(root, $"Training {i}.w3x"));
        catalog.Import(
            new(1, [new((await Fingerprints.Hash(extra)).Sha256, "Training", "1", "fixture", "known_cheat")])
        );
        var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
        using var view = new MapReviewForm(
            await service.ScanAsync(root, false, default),
            service,
            simple: true,
            recycle: path => File.Move(path, Path.Combine(sample, Path.GetFileName(path) + ".recycled"))
        );
        view.Size = view.MinimumSize;
        view.Show(host);
        var grid = (WardGrid)view.Controls.Find("ReviewGrid", true).Single();
        var pick = grid.Columns["ReviewPick"]!;
        Button ButtonFor(string name) => (Button)view.Controls.Find("Review" + name, true).Single();
        void Click(string name) => ButtonFor(name).PerformClick();
        void Toggle(int n) =>
            grid.DiagnosticClickCell(
                pick.Index,
                grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[2].Value, Name(n))).Index
            );
        async Task Apply(Action click, string verb, string screen, bool cancel = false)
        {
            Form? Prompt() => Application.OpenForms.Cast<Form>().SingleOrDefault(w => w.Owner == view && w.Modal);
            view.BeginInvoke(click);
            for (int i = 0; i < 150 && Prompt() == null; i++)
                await Task.Delay(40);
            var prompt = Prompt()
                ?? throw new InvalidOperationException(
                    $"No batch confirmation for {verb}. {view.Controls.Find("ReviewStatus", true).Single().Text}"
                );
            var apply = (Button)prompt.Controls.Find("ReviewConfirm", true).Single();
            if (apply.Text != verb || prompt.AcceptButton != prompt.CancelButton || prompt.CancelButton == null)
                throw new InvalidOperationException($"Expected {verb} and Cancel by default. Found {apply.Text}.");
            if (screen == "batch-all")
            {
                var body = (WardEvidence)prompt.Controls.Find("ReviewFacts", true).Single();
                var forward = (Button)prompt.Controls.Find("PreviewNext", true).Single();
                await shot(prompt, screen);
                forward.PerformClick();
                if (forward.Enabled || !body.PlainText().Contains(Name(8)) || apply.Text != verb)
                    throw new InvalidOperationException(
                        "Paging must keep the entire selection and show the last file."
                    );
                screen = "batch-all-last";
            }
            await shot(prompt, screen);
            if (cancel)
                prompt.CancelButton.PerformClick();
            else
                apply.PerformClick();
            // The modal message loop must unwind before testing for a second prompt.
            for (int i = 0; i < 200 && (Prompt() == prompt || !grid.Enabled && Prompt() == null); i++)
                await Task.Delay(40);
            if (Prompt() != null || !grid.Enabled || view.IsDisposed)
                throw new InvalidOperationException($"Expected a single confirmation for {verb}.");
        }
        Click("Guide");
        if (!pick.Visible || grid.RowCount != 11)
            throw new InvalidOperationException("Eleven flagged sample files expected.");
        Click("SelectAll");
        await Apply(() => Click("Action"), "Recycle (11)", "batch-all", cancel: true);
        Click("Clear");
        if (ButtonFor("Clear").Enabled)
            throw new InvalidOperationException("Clear all left some maps checked.");
        Toggle(3);
        Toggle(4);
        grid.CurrentCell = grid.Rows[0].Cells[0];
        view.DiagnosticShortcut(Keys.Alt | Keys.Right);
        if (grid.CurrentCellAddress.Y != 1)
            throw new InvalidOperationException("Alt+Right must advance to the next result.");
        view.DiagnosticShortcut(Keys.Alt | Keys.Left);
        if (grid.CurrentCellAddress.Y != 0 || !ButtonFor("Clear").Enabled)
            throw new InvalidOperationException("Alt+Left must return without clearing checked files.");
        grid.DiagnosticClickHeader(2);
        grid.DiagnosticClickHeader(2);
        grid.CurrentCell = grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[2].Value, Name(3))).Cells[0];
        await shot(view, "batch-selection");
        await Apply(() => Click("Action"), "Recycle (2)", "batch-cancel", cancel: true);
        if (Directory.EnumerateFiles(sample, "*.recycled").Any() || !ButtonFor("Clear").Enabled)
            throw new InvalidOperationException("Cancel must preserve files and checkmarks.");
        await Apply(() => Click("Quarantine"), "Quarantine (2)", "batch-quarantine");
        if (
            !File.Exists(Path.Combine(root, "Quarantine", Name(3) + ".disabled"))
            || File.Exists(Target(4))
            || grid.RowCount != 9
            || ButtonFor("Clear").Enabled
        )
            throw new InvalidOperationException("Sorting must retain exact selections and rechecking must clear them.");
        Click("SelectAll");
        await Apply(() => Click("Action"), "Recycle (9)", "batch-recycle");
        if (Directory.EnumerateFiles(sample, "*.recycled").Count() != 9 || grid.RowCount != 2)
            throw new InvalidOperationException("Expected nine sample moves and two unblocked names.");
        Click("SelectAll");
        await shot(view, "batch-names");
        await Apply(() => Click("Action"), "Rename (2)", "batch-rename");
        var missing = grid.Rows.Cast<DataGridViewRow>().Select(row => row.Cells[2].Value?.ToString()).ToArray();
        if (
            missing.Length != 2
            || !missing.Contains(Name(6))
            || !missing.Contains(Name(8))
            || !ButtonFor("Download").Visible
            || ButtonFor("Clear").Enabled
        )
            throw new InvalidOperationException(
                "Expected only the newest release of each series. Found " + string.Join(", ", missing)
            );
        Click("SelectAll");
        await shot(view, "batch-missing");
        if (copy)
            await Apply(() => _ = view.CheckSampleBatch([Saved(8), Saved(6)]), "Copy to folder (2)", "batch-copy");
        else
            await Apply(() => Click("Action"), "Download and add (2)", "batch-download");
        var summary = ((WardEvidence)view.Controls.Find("ReviewDetails", true).Single()).PlainText();
        if (
            server.Requests != (copy ? 0 : 2)
            || pick.Visible
            || !new[] { "2 quarantined", "9 recycled", "2 renamed", "2 added" }.All(summary.Contains)
            || File.Exists(Target(5))
            || File.Exists(Target(7))
            || !new[] { 3, 4, 6, 8 }.All(n => File.ReadAllBytes(Target(n)).SequenceEqual(File.ReadAllBytes(Saved(n))))
        )
            throw new InvalidOperationException("Wrong batch counts or final files. " + summary);
        await shot(view, "batch-applied");
    }

    static void WriteLocalMap(string path, string title, bool minimap = false)
    {
        byte[] header = new byte[512];
        "HM3W"u8.CopyTo(header);
        Encoding.UTF8.GetBytes(minimap ? "River Crossing 0.9" : title).CopyTo(header, 8);
        using var file = File.Create(path);
        file.Write(header);
        if (!minimap)
            return;
        // Reused map header, then an aligned archive at 1024 with a 24 × 24
        // war3mapMap.tga and a v31 war3map.w3i. The encrypted tables depend
        // only on the two member names, flags and fixed sizes.
        file.Write(new byte[512]);
        file.Write(Convert.FromHexString("4D50511A200000003208000000000000F2070000120800000200000002000000"));
        byte[] tga = new byte[18 + 24 * 24 * 3];
        tga[2] = 2;
        tga[12] = tga[14] = 24;
        tga[16] = 24;
        tga[17] = 0x20;
        for (int y = 0; y < 24; y++)
        for (int x = 0; x < 24; x++)
        {
            bool river = Math.Abs(x - y) < 3;
            bool trail = Math.Abs(x + y - 22) < 2;
            int offset = 18 + 3 * (y * 24 + x);
            // TGA pixels are stored in blue, green, red order.
            if (river)
                (tga[offset], tga[offset + 1], tga[offset + 2]) = (160, 124, 61);
            else if (trail)
                (tga[offset], tga[offset + 1], tga[offset + 2]) = (98, 163, 186);
            else
                (tga[offset], tga[offset + 1], tga[offset + 2]) = (48, (byte)(85 + x * y % 37), 57);
        }
        file.Write(tga);
        byte[] info = new byte[256];
        info[0] = 31;
        int start = 28;
        void Field(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            bytes.CopyTo(info, start);
            start += bytes.Length + 1;
        }
        Field(title);
        Field("Fixture team");
        Field("|cff22ccffCross the river|r|nDefend the bridge");
        Field("2–6");
        start += 65;
        Field("");
        Field("Hold the east bank.");
        Field("First crossing");
        Field("");
        file.Write(info);
        file.Write(
            Convert.FromHexString(
                "C4FECC7085CA6BD9D27B5DBDBD581C0DEEEA2A0CCE45E77450707BBB293FC354"
                    + "AB67483D73D508CA77C735F8AD5934E8B671C0B2B28272F1E1C0CB047F98EFA7"
            )
        );
    }

    static async Task CheckLocalMaps(MainForm host, string scratch, Action<bool, string> check)
    {
        string root = Directory.CreateDirectory(Path.Combine(scratch, "library")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(root, "Nested")).FullName;
        WriteLocalMap(Path.Combine(root, "river.w3x"), "|cff00ff00River Crossing|r", minimap: true);
        WriteLocalMap(Path.Combine(nested, "nested.w3x"), "Nested map");
        for (int i = 0; i < 70; i++)
            WriteLocalMap(Path.Combine(root, $"map-{i}.w3x"), i == 69 ? "Battle Tanks 9.22" : $"Map {i}");
        string state = Path.Combine(scratch, "state");
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        AddLibraryFixtureRelease(state, Path.Combine(root, "river.w3x"));
        var earlier = await Fingerprints.Hash(Path.Combine(root, "map-2.w3x"), requiredRoot: root);
        string sourceCache = Path.Combine(state, "official-sources.json");
        var releases = Json.Read<OfficialSnapshot>(File.ReadAllText(sourceCache));
        releases.Releases.Add(
            releases.Releases.Single(r => r.Name == "River_Crossing_2.0.w3x") with
            {
                Sha256 = earlier.Sha256,
                Superseded = true,
            }
        );
        File.WriteAllText(sourceCache, Json.Write(releases));
        using var official = new OfficialSources(state);
        var choices = new SettingsStore(Path.Combine(scratch, "folder-choices.json"));
        using var page = new LocalMapsForm(
            root,
            catalog,
            new ScanService(AppContext.BaseDirectory, scratch),
            official,
            () => { }
        )
        {
            IsConfirmed = scope => choices.Load().Value.ConfirmedLargeMapFolders.Contains(scope),
            RememberFolder = scope => choices.Save(new() { ConfirmedLargeMapFolders = [scope] }),
        };
        PreviewHandles(page);
        var grid = (WardGrid)page.Controls.Find("LocalMapsGrid", true).Single();
        var status = (Label)page.Controls.Find("LocalMapsStatus", true).Single();
        var progress = (ProgressBar)page.Controls.Find("LocalMapsProgress", true).Single();
        var picture = (PictureBox)page.Controls.Find("LocalMapPreview", true).Single();
        var detail = (WardEvidence)page.Controls.Find("LocalMapsSelection", true).Single();
        var analyze = page.Controls.Find("LocalMapsAnalyze", true).OfType<Button>().SingleOrDefault();
        var viewScan = page.Controls.Find("LocalMapsShowScan", true).OfType<Button>().SingleOrDefault();
        check(analyze == null && viewScan == null, "Local maps exposes only verification actions");
        bool VerificationOnly()
        {
            return page.Controls.Find("LocalMapsAnalyze", true).Length == 0
                && page.Controls.Find("LocalMapsShowScan", true).Length == 0;
        }
        check(
            grid.RowCount == 0 && catalog.InventoryForFolder(root).Count == 0,
            "creating a hidden Local maps workspace performs no folder work"
        );
        var cancel = (WardButton)page.Controls.Find("LocalMapsCancel", true).Single();
        var refresh = (WardButton)page.Controls.Find("LocalMapsRead", true).Single();
        page.Show();
        check(
            page.IsProcessing && cancel.Enabled && cancel.Visible && !refresh.Enabled,
            "showing Local maps starts the first folder read with an enabled Cancel action"
        );
        cancel.PerformClick();
        for (int i = 0; i < 120 && page.IsProcessing; i++)
            await Task.Delay(25);
        check(
            !page.IsProcessing
                && status.Text.Contains("Cancelled")
                && refresh.Enabled
                && refresh.Text == "Refresh"
                && catalog.InventoryForFolder(root).Count == 0,
            "cancelling discovery stops before opening maps and leaves Refresh available"
        );
        page.Hide();
        page.Show();
        check(
            !page.IsProcessing && status.Text.Contains("Cancelled"),
            "switching away and back does not restart a cancelled read"
        );
        var proceed = (WardButton)page.Controls.Find("LocalMapsContinue", true).Single();
        var remember = (CheckBox)page.Controls.Find("LocalMapsRemember", true).Single();
        check(
            page.ConfirmFixtureSize(10_000_000_000).IsCompletedSuccessfully && !proceed.Visible,
            "exactly 10 GB does not require confirmation"
        );
        var pending = page.ConfirmFixtureSize(10_000_000_001);
        check(
            proceed.Visible && !pending.IsCompleted && cancel.Enabled && !remember.Checked,
            "over 10 GB pauses before hashing and requires an explicit choice"
        );
        remember.Checked = true;
        cancel.PerformClick();
        await pending;
        check(
            !proceed.Visible
                && choices.Load().Value.ConfirmedLargeMapFolders.Count == 0
                && catalog.InventoryForFolder(root).Count == 0,
            "cancelling the large folder check saves no decision and opens no map"
        );
        pending = page.ConfirmFixtureSize(11_000_000_000);
        check(!remember.Checked && proceed.Visible, "a new large folder check starts without opting in");
        remember.Checked = true;
        proceed.PerformClick();
        await pending;
        check(
            page.ConfirmFixtureSize(12_000_000_000).IsCompletedSuccessfully
                && !proceed.Visible
                && choices.Load().Value.ConfirmedLargeMapFolders.Single() == new MapFolderScope(root, false),
            "Continue can remember a large folder across settings reloads"
        );
        foreach (var scope in new[] { new MapFolderScope(root, true), new MapFolderScope(nested, false) })
        {
            pending = page.ConfirmFixtureSize(12_000_000_000, scope);
            check(
                !pending.IsCompleted && proceed.Visible,
                "changing folder or recursion requires separate confirmation"
            );
            cancel.PerformClick();
            await pending;
        }
        bool streamed = false;
        string? picked = null;
        status.TextChanged += (_, _) =>
        {
            if (!streamed && status.Text.StartsWith("Checked 1 of"))
            {
                streamed = grid.RowCount == 1;
                grid.CurrentCell = grid.Rows[0].Cells[0];
                picked = grid.Rows[0].Cells[1].Value as string;
                cancel.PerformClick();
            }
        };
        refresh.PerformClick();
        for (int i = 0; i < 240 && page.IsProcessing; i++)
            await Task.Delay(25);
        check(
            streamed
                && !page.IsProcessing
                && status.Text.Contains("Cancelled")
                && grid.RowCount == 1
                && catalog.FolderFingerprints(root, true).Count == 1,
            "Cancel during hashing keeps the completed row and stops the remaining queue"
        );
        refresh.PerformClick();
        for (int i = 0; i < 240 && page.IsProcessing; i++)
            await Task.Delay(25);
        var split = (WardSplit)page.Controls.Find("LocalMapsSplit", true).Single();
        int originalHeight = grid.Height;
        split.Share = 0.35;
        check(
            grid.Height < originalHeight
                && split.BarBounds.Top == grid.Bottom
                && picked == grid.CurrentRow?.Cells[1].Value as string,
            "the divider gives details more space without changing the selected file"
        );
        split.Share = double.NaN;
        page.Hide();
        check(
            streamed
                && grid.RowCount == 71
                && progress.Value == 100
                && picked == grid.CurrentRow?.Cells[1].Value as string,
            "checked rows stream before the full list and incoming rows preserve the user's selection"
        );
        var river = grid.Rows.Cast<DataGridViewRow>().Single(r => (string?)r.Cells[1].Value == "river.w3x");
        check(
            grid.Rows.Cast<DataGridViewRow>()
                .Any(r => (string?)r.Cells[1].Value == "map-1.w3x" && (string?)r.Cells[3].Value == "Unknown map"),
            "unsupported files have an explicit neutral verdict after hashing"
        );
        var gap = grid.Rows.Cast<DataGridViewRow>().Single(r => (string?)r.Cells[1].Value == "map-69.w3x");
        grid.CurrentCell = gap.Cells[0];
        check(
            (string?)gap.Cells[0].Value == "Battle Tanks 9.22",
            $"isolated title read on the hidden desktop returned {gap.Cells[0].Value} ({detail.PlainText()})"
        );
        check(
            (string?)gap.Cells[3].Value == "Older version (Unverified)"
                && detail.Document.OfType<EvidenceBadge>().ToArray() is [{ Flag: MapFlags.OlderUnsupported } unlisted]
                && unlisted.Note.Contains("9.22")
                && !detail.PlainText().Contains("Unknown map"),
            "an unlisted older version gives one unverified verdict and explains the missing hash"
        );
        check(
            (string?)river.Cells[0].Value == "River Crossing"
                && catalog.InventoryForFolder(root).Count == 71
                && catalog.FolderFingerprints(root, true).Count == 71
                && VerificationOnly()
                && grid.Rows.Cast<DataGridViewRow>().All(r => ((string)r.Cells[2].Value!).Contains("SHA-1")),
            "Refresh resolves titles and both hashes for the selected scope without starting analysis or including subfolders"
        );
        grid.CurrentCell = river.Cells[0];
        for (int i = 0; i < 100 && picture.Image == null; i++)
            await Task.Delay(20);
        check(picture.Image is { Width: 24, Height: 24 }, "the selected map's bounded TGA minimap reaches the preview");
        var previewSplit = (WardSplit)page.Controls.Find("LocalMapPreviewSplit", true).Single();
        var image = picture.Image;
        int previewWidth = picture.Width,
            listHeight = grid.Height;
        previewSplit.Share = 0.35;
        check(
            picture.Width > previewWidth
                && grid.Height == listHeight
                && ReferenceEquals(image, picture.Image)
                && grid.CurrentRow == river,
            "Widening the map preview preserves the thumbnail, selected map and list height"
        );
        previewSplit.Share = double.NaN;
        check(
            detail.PlainText().Contains("Map info") && !detail.PlainText().Contains("River Crossing 0.9"),
            "the map info title replaces the old header in the default details"
        );
        check(
            detail.PlainText().Contains("Fixture team")
                && detail.PlainText().Contains("Defend the bridge")
                && !detail.PlainText().Contains("|cff")
                && !detail.PlainText().Contains("|n"),
            "the selected map shows its author and description without Warcraft markup"
        );
        var images = (WardComboBox)page.Controls.Find("LocalMapArtwork", true).Single();
        images.SelectedIndex = 1;
        for (int i = 0; i < 100 && !detail.PlainText().Contains("First crossing"); i++)
            await Task.Delay(20);
        check(
            picture.Image == null
                && detail.PlainText().Contains("Hold the east bank.")
                && detail.PlainText().Contains("First crossing"),
            "switching to loading text does not show a minimap as loading artwork"
        );
        images.SelectedIndex = 0;
        for (int i = 0; i < 100 && picture.Image == null; i++)
            await Task.Delay(20);
        check(
            picture.Image != null && !detail.PlainText().Contains("Hold the east bank."),
            "the minimap and description return together"
        );
        page.AdvancedMode = true;
        // This fixture uses the Team OZE release feed. Its v2.0 predates the
        // releases bundled in the signed catalog, even after the file is renamed.
        const string verifiedOlder = "Older release (Verified)";
        check(
            detail.Document.OfType<EvidenceField>().Any(f => f.Label == "Map header" && f.Value == "River Crossing 0.9")
                && detail.AccessibleDescription == detail.PlainText()
                && ControlHelp.GridDetailFor(grid, river.Index, 0).Contains("River Crossing 0.9")
                && (string?)river.Cells[3].Value == verifiedOlder,
            "Advanced mode explains a different header without changing verification"
        );
        page.AdvancedMode = false;
        check(
            !detail.PlainText().Contains("River Crossing 0.9") && detail.AccessibleDescription == detail.PlainText(),
            "leaving Advanced mode hides the header in the visible and accessible selection"
        );
        // The four-channel JPEG fixture runs end to end in LocalMapMetadataTests.
        page.Show();
        var stats = (Button)page.Controls.Find("LocalReaderStats", true).Single();
        stats.PerformClick();
        var report = page.Controls.Find("LocalReaderReport", true).Single();
        check(
            report.Visible
                && report.Text.Contains("AppContainer")
                && report.Text.Contains("cached titles")
                && report.Text.Contains("overhead"),
            "reader stats separate cached titles from isolated selection reads"
        );
        var measure = (Button)page.Controls.Find("LocalRereadTitles", true).Single();
        measure.PerformClick();
        for (int i = 0; i < 240 && page.IsProcessing; i++)
            await Task.Delay(25);
        check(
            !page.IsProcessing
                && report.Text.Contains("71 title reads")
                && report.Text.Contains("0 cached titles")
                && report.Text.Contains("0 failed requests")
                && grid.CurrentRow == river,
            "one-shot title measurement includes cached files and retains selection"
        );
        stats.PerformClick();
        var load = (WardButton)page.Controls.Find("LoadMapImage", true).Single();
        grid.CurrentCell = gap.Cells[0];
        check(
            load.Visible && picture.Image == null,
            "unverified maps require a click before decoding artwork by default"
        );
        page.SetMapArtwork(MapArtworkMode.All);
        check(!load.Visible, "All maps opts into automatic image reads for unverified files");
        grid.CurrentCell = river.Cells[0];
        for (int i = 0; i < 100 && picture.Image == null; i++)
            await Task.Delay(20);
        page.SetMapArtwork(MapArtworkMode.Manual);
        check(
            load.Visible && picture.Image == null && detail.PlainText().Contains("Fixture team"),
            "manual artwork clears even a verified image while keeping the description"
        );
        load.PerformClick();
        for (int i = 0; i < 100 && picture.Image == null; i++)
            await Task.Delay(20);
        check(
            picture.Image is { Width: 24, Height: 24 } && !load.Visible,
            "Load image displays the selected minimap on demand"
        );
        images.SelectedIndex = 1;
        check(load.Visible && picture.Image == null, "one manual load does not enable automatic loading screens");
        images.SelectedIndex = 0;
        page.SetMapArtwork(MapArtworkMode.VerifiedOnly);
        for (int i = 0; i < 100 && picture.Image == null; i++)
            await Task.Delay(20);
        check(picture.Image != null, "a verified older release qualifies for automatic artwork");
        page.Hide();
        check(
            !page.Controls.Find("LocalMapsVerify", true).Any()
                && !page.Controls.Find("LocalMapsNeedsHash", true).Any()
                && catalog.Location(Path.Combine(root, "map-1.w3x")) is { Sha256.Length: 64, Sha1.Length: 40 },
            "the library needs no separate hashing command or filter for unselected files"
        );
        var normalSize = page.Size;
        page.Size = new Size(page.LogicalToDeviceUnits(936), page.LogicalToDeviceUnits(645));
        check(
            !grid.Columns[2].Visible
                && detail.Controls.OfType<WardButton>().Count() >= 3
                && detail.Controls.OfType<WardButton>().All(b => b.Bottom <= detail.Parent!.ClientSize.Height),
            "at compact width hashes leave the table and both copy actions and the file path fit beside the verdict"
        );
        page.Width = page.LogicalToDeviceUnits(1240);
        string hashes = (string?)river.Cells[2].Value ?? "";
        check(
            hashes.Contains("SHA-256")
                && hashes.Contains("SHA-1")
                && hashes.Contains(catalog.Location(Path.Combine(root, "river.w3x"))!.Sha256[..8]),
            "the library identifies both local digests and shows the file's SHA-256 in the table"
        );
        var hashColumn = grid.Columns[2];
        check(
            hashColumn.Visible
                && hashColumn.FillWeight < grid.Columns[0].FillWeight
                && hashColumn.FillWeight < grid.Columns[1].FillWeight
                && grid.Columns[3].DisplayIndex < hashColumn.DisplayIndex
                && !status.Text.StartsWith("71 map files"),
            "Map names and verdicts precede compact hashes without a duplicate file count"
        );
        hashColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
        hashColumn.Width = hashColumn.MinimumWidth;
        string narrowHashes = (string)river.Cells[2].Value!;
        hashColumn.Width += 120;
        string wideHashes = (string)river.Cells[2].Value!;
        check(
            wideHashes.Length > narrowHashes.Length
                && wideHashes.Contains(catalog.Location(Path.Combine(root, "river.w3x"))!.Sha256[..16]),
            "widening the file hashes column reveals more characters of both digests"
        );
        string fullHashHelp = ControlHelp.GridDetailFor(grid, river.Index, 2);
        var fileForHelp = catalog.Location(Path.Combine(root, "river.w3x"))!;
        check(
            fullHashHelp == $"SHA-256: {fileForHelp.Sha256}\nSHA-1: {fileForHelp.Sha1}"
                && ControlHelp.GridDetailFor(grid, river.Index, 1) == fileForHelp.Path,
            "the hash and filename cells expose precisely their full values in context help at any width"
        );
        hashColumn.Width = 720;
        check(
            ((string)river.Cells[2].Value!).Contains(catalog.Location(Path.Combine(root, "river.w3x"))!.Sha256)
                && !((string)river.Cells[2].Value!).Contains('…'),
            "a wide enough column shows full digests without ellipses"
        );
        hashColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        page.Size = normalSize;
        bool VerifiedWithAge(Color ink) =>
            detail.Document.OfType<EvidenceBadge>().ToArray()
                is [{ Text: verifiedOlder, Icon: WardIcon.Shield, Flag: MapFlags.None } verified]
            && verified.Argb == ink.ToArgb()
            && verified.Note.Contains("11.4c-hf9");
        bool expectedAnalysis = false;
        check(
            (string?)river.Cells[3].Value == verifiedOlder
                && (analyze?.Enabled ?? false) == expectedAnalysis
                && viewScan?.Enabled != true
                && VerificationOnly()
                && VerifiedWithAge(Color.FromArgb(112, 202, 150))
                && detail
                    .Document.OfType<EvidenceField>()
                    .Where(f => f.Mono && !f.FilePath)
                    .Select(f => (f.Label, f.Value.Length))
                    .SequenceEqual([("SHA-256", 64), ("SHA-1", 40)]),
            "a renamed release has a green verified verdict and both full hashes"
        );
        page.TrustedColor = Color.Indigo;
        check(
            VerifiedWithAge(Color.Indigo) && VerificationOnly(),
            "the selected local release picks up a custom badge outline without a scan"
        );
        page.TrustedColor = AppTheme.Good;
        check(
            detail
                .Document.OfType<EvidenceField>()
                .Any(f => f.Label == "Official publisher" && f.Value == "Team OZE (GitHub)")
                && detail
                    .Document.OfType<EvidenceField>()
                    .Any(f => f.Label == "Official release" && f.Value.Contains("v2.0")),
            "a renamed verified file shows its publisher and matched release version"
        );
        var digestButtons = detail.Controls.Find("CopyEvidenceValue", false).OfType<Button>().ToArray();
        var capturedValues = new List<string>();
        using (var copyPage = new WardEvidence(_ => false, capturedValues.Add) { Width = detail.Width })
        {
            copyPage.SetDocument(detail.Document);
            foreach (var button in copyPage.Controls.Find("CopyEvidenceValue", false).OfType<Button>())
                button.PerformClick();
        }
        check(
            digestButtons.Select(b => b.AccessibleName).SequenceEqual(["Copy SHA-256", "Copy SHA-1", "Copy Path"])
                && capturedValues.SequenceEqual(
                    detail.Document.OfType<EvidenceField>().Where(f => f.Mono).Select(f => f.Value)
                ),
            "individual keyboard-accessible copy actions send the full digests and path to the clipboard writer"
        );
        var verified = catalog.Location(Path.Combine(root, "river.w3x"))!;
        var rules = new ScanService(AppContext.BaseDirectory, scratch).RulesVersion;
        catalog.SaveScannedFile(
            verified,
            new(
                verified.Sha256,
                ScanService.EngineVersion,
                rules,
                "partial_no_known_signature_match",
                "partial_unreadable_members",
                "{}",
                "Fixture report",
                DateTime.UtcNow,
                verified.Sha1
            )
        );
        ((CheckBox)page.Controls.Find("LocalMapsRecursive", true).Single()).Checked = true;
        await page.ReadFolder(root);
        check(
            grid.RowCount == 72
                && grid.Rows.Cast<DataGridViewRow>().Any(r => (string?)r.Cells[0].Value == "Nested map"),
            "subfolder maps appear only after an explicit recursive read"
        );
        // In filename order nested.w3x now precedes river.w3x. Virtual rows
        // identify positions, so verify the selection before using the new row.
        river = grid.Rows.Cast<DataGridViewRow>().Single(r => (string?)r.Cells[1].Value == "river.w3x");
        check(
            river.Selected && grid.CurrentRow == river,
            "A recursive refresh keeps the current file selected after an earlier insertion"
        );
        grid.ClearSelection();
        grid.CurrentCell = river.Cells[0];
        river.Selected = true;
        var filter = (TextBox)page.Controls.Find("LocalMapFilter", true).Single();
        string copy = Path.Combine(root, "River_Crossing_2.0~1.w3x"),
            alias = Path.Combine(root, "alias.w3x");
        WriteLocalMap(copy, "Alternate arena");
        WriteLocalMap(alias, "|cff44bb88River Crossing 2.0|r");
        filter.Text = "crOssing";
        await page.ReadFolder(root);
        check(
            grid.RowCount == 3
                && grid.Rows.Cast<DataGridViewRow>()
                    .All(r =>
                        (string?)r.Cells[1].Value == "river.w3x"
                            ? (string?)r.Cells[3].Value == verifiedOlder
                            : (string?)r.Cells[3].Value == MapFlagText.Fraudulent
                    ),
            "the live filter includes late-arriving titles and filenames, and only matching bytes get a verified badge"
        );
        page.FindBySha1(catalog.Location(alias)!.Sha1.ToUpperInvariant());
        check(
            grid.RowCount == 1 && (string?)grid.Rows[0].Cells[1].Value == "alias.w3x",
            "a Match link selects only the exact SHA-1, independent of case"
        );
        page.FindBySha1(new string('0', 40));
        check(grid.RowCount == 0, "a missing historical map cannot be matched by title");
        filter.Text = "aliAS   \t\"River Crossing\"";
        check(
            grid.RowCount == 1 && (string?)grid.Rows[0].Cells[1].Value == "alias.w3x",
            "unquoted terms and quoted phrases can match different fields in one row"
        );
        filter.Text = "\"Crossing River\"";
        check(grid.RowCount == 0, "quoted words must appear together in order");
        filter.Text = "Crossing River";
        check(grid.RowCount == 3, "removing quotes can expand the set of matching files");
        page.SetSplitSearch(false);
        check(grid.RowCount == 0, "phrase mode immediately reapplies the current search");
        page.SetSplitSearch(true);
        check(grid.RowCount == 3, "switching back to word search restores cross-field matches");
        filter.Text = "alias.w3x";
        check(
            grid.RowCount == 1
                && (string?)grid.Rows[0].Cells[3].Value == MapFlagText.Fraudulent
                && detail.Document.OfType<EvidenceBadge>().Single().Argb == AppTheme.FakeMap.ToArgb()
                && catalog.Location(copy)?.Sha256.Length == 64,
            "an unsupported hash using the publisher's in-game title is flagged and filtered-out files are also checked"
        );
        var altered = catalog.Location(alias)!;
        check(
            detail.Document.OfType<EvidenceField>().Any(f => f.Label == "File SHA-256" && f.Value == altered.Sha256)
                && detail
                    .Document.OfType<EvidenceField>()
                    .Where(f => f.Label == "Official SHA-256")
                    .Select(f => f.Value)
                    .SequenceEqual([verified.Sha256, earlier.Sha256]),
            "a publisher namesake identifies its local SHA-256 and every distinct expected publisher hash"
        );
        catalog.Import(new(1, [new(altered.Sha256, "Fixture cheat", "1", "fixture", "known_cheat")]));
        filter.Text = $"alias.w3x {MapFlagText.Fraudulent}";
        await page.RefreshSavedEvidence();
        check(
            grid.RowCount == 1
                && (string?)grid.Rows[0].Cells[3].Value == "Known cheat"
                && detail
                    .Document.OfType<EvidenceBadge>()
                    .Select(b => b.Argb)
                    .SequenceEqual([AppTheme.Danger.ToArgb(), AppTheme.FakeMap.ToArgb()])
                && (viewScan?.Enabled == true) == expectedAnalysis,
            "a catalog cheat has one red table finding and keeps its publisher mismatch in Details"
        );
        {
            catalog.SaveScan(
                new(
                    altered.Sha256,
                    ScanService.EngineVersion,
                    rules,
                    ScanVerdict.KnownPackMatch,
                    "all_enumerated_live_members",
                    "{}",
                    "Historical report",
                    DateTime.UtcNow,
                    altered.Sha1
                )
            );
            await page.RefreshSavedEvidence();
            check(
                (string?)grid.Rows[0].Cells[3].Value == "Known cheat"
                    && !detail.PlainText().Contains("Historical report"),
                "public verification uses the reviewed definition even with a scan saved for the same file"
            );
        }
        page.CheckLargeLocalFilter(check);
    }

    static void AddLibraryFixtureRelease(string state, string path)
    {
        const string name = "River_Crossing_2.0.w3x",
            page = OfficialSources.LegionPage;
        string cache = Path.Combine(state, "official-sources.json");
        var snapshot = File.Exists(cache)
            ? Json.Read<OfficialSnapshot>(File.ReadAllText(cache))
            : new(DateTime.UtcNow, []);
        using var stream = File.OpenRead(path);
        string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        // One old series release and a second filename for the same synthetic bytes.
        // Only the canonical asset establishes a version within Legion TD.
        const string original = "Legion_TD_2.0_Team_OZE.w3x";
        snapshot.Releases.Add(
            new(
                original,
                "v2.0",
                digest,
                page + "/tag/v2.0",
                page + "/download/v2.0/" + original,
                69,
                DateTime.UtcNow,
                false
            )
        );
        snapshot.Releases.Add(
            new(name, "v2.0", digest, page + "/tag/v2.0", page + "/download/v2.0/" + name, 70, DateTime.UtcNow, false)
        );
        File.WriteAllText(cache, Json.Write(snapshot));
    }

    static async Task<MapReviewForm> ReviewFixture(
        string state,
        MainForm? notify = null,
        bool simple = false,
        bool missingOfficial = false
    )
    {
        string scratch = Directory.CreateDirectory(Path.Combine(state, "review-example")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(scratch, "Download")).FullName;
        string original = "Legion_TD_11.4_Team_OZE.w3x";
        string one = Path.Combine(root, "Legion_TD_11.4_Team_OZE~1.w3x");
        string copy = Path.Combine(root, "River_Crossing_2_1.w3x");
        string previous = Path.Combine(root, "Legion_TD_10.9_Team_OZE.w3x");
        string changed = Path.Combine(root, "Forest Defense.w3m");
        WriteLocalMap(one, "|cff00ff00Legion TD 11.4|r");
        WriteLocalMap(copy, "River Crossing 1.0", minimap: true);
        WriteLocalMap(Path.Combine(root, "River_Crossing_2.1.w3x"), "River Crossing 1.0", minimap: true);
        WriteLocalMap(previous, "Legion TD 10.9");
        WriteLocalMap(changed, "Forest Defense");
        string page = OfficialSources.LegionPage;
        var old = await Fingerprints.Hash(one, requiredRoot: root);
        var earlier = await Fingerprints.Hash(previous, requiredRoot: root);
        string newer = "Legion_TD_11.5_Team_OZE.w3x";
        string sampleRelease = Path.Combine(scratch, newer);
        WriteLocalMap(sampleRelease, "Legion TD 11.5", minimap: true);
        var latest = await Fingerprints.Hash(sampleRelease, requiredRoot: scratch);
        if (missingOfficial)
        {
            WriteLocalMap(Path.Combine(root, newer), "Legion TD 11.5");
            WriteLocalMap(
                Path.Combine(root, "Legion_TD_10.9_Team_OZE~2.w3x"),
                "Legion TD 11.5 Team OZE",
                minimap: true
            );
        }
        string oldest = "Legion_TD_10.7_Team_OZE.w3x";
        WriteLocalMap(Path.Combine(root, oldest), "Legion TD 10.7");
        var oldestFile = await Fingerprints.Hash(Path.Combine(root, oldest), requiredRoot: root);
        File.WriteAllText(
            Path.Combine(scratch, "official-sources.json"),
            Json.Write(
                new OfficialSnapshot(
                    DateTime.UtcNow,
                    [
                        new(
                            "Legion_TD_11.3_Team_OZE.w3x",
                            "11.3",
                            new string('d', 64),
                            page + "/tag/11.3",
                            page + "/download/11.3/Legion_TD_11.3_Team_OZE.w3x",
                            38,
                            DateTime.UtcNow,
                            false
                        ),
                        new(
                            oldest,
                            "10.7",
                            oldestFile.Sha256,
                            page + "/tag/10.7",
                            page + "/download/10.7/" + oldest,
                            39,
                            DateTime.UtcNow,
                            false
                        ),
                        new(
                            Path.GetFileName(previous),
                            "10.9",
                            earlier.Sha256,
                            page + "/tag/10.9",
                            page + "/download/10.9/" + Path.GetFileName(previous),
                            40,
                            DateTime.UtcNow,
                            false
                        ),
                        new(
                            original,
                            "11.4",
                            old.Sha256,
                            page + "/tag/11.4",
                            page + "/download/11.4/" + original,
                            41,
                            DateTime.UtcNow,
                            false
                        ),
                        new(
                            newer,
                            "11.5",
                            latest.Sha256,
                            page + "/tag/11.5",
                            page + "/download/11.5/" + newer,
                            42,
                            DateTime.UtcNow,
                            false
                        ),
                    ]
                )
            )
        );
        var catalog = new Catalog(Path.Combine(scratch, "review.sqlite"));
        var sources = new OfficialSources(scratch);
        // The sample download has its own bytes. Keep the live signed 11.5 out of this fixture.
        new MapCatalogs(scratch, catalog, sources).Enable(MapCatalogs.Signed, false);
        catalog.Import(
            new(
                1,
                [
                    new(
                        (await Fingerprints.Hash(changed, requiredRoot: root)).Sha256,
                        "Forest Defense",
                        "1",
                        "fixture",
                        "known_cheat"
                    ),
                ]
            )
        );
        var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
        var review = await service.ScanAsync(root, false, default);
        if (
            review.Files.Count(f =>
                f.Finding is MapReviewFinding.KnownCheat or MapReviewFinding.Rename or MapReviewFinding.Duplicate
            ) != 3
            || review.Files.Count(f => f.Older != null) != 2
            || review.Offers.Count(o => o.Update) != 1
        )
            throw new InvalidOperationException(
                "Expected three suggestions, two older releases and one available update. "
                    + string.Join(", ", review.Files.Select(f => $"{f.Finding} {f.Older?.Version}"))
                    + $" · Updates {review.Offers.Count(o => o.Update)}"
            );
        notify?.ShowAvailableUpdates(review);
        // Only the missing-copy walkthrough confirms a move. Its adapter can move just
        // the disposable sample to a sibling directory, never to the Windows shell.
        void RecycleSample(string path)
        {
            if (!missingOfficial || path != Path.Combine(root, newer))
                throw new InvalidOperationException("Unexpected recycle target in the preview.");
            File.Move(path, Path.Combine(scratch, "recycled-example.w3x"));
        }
        var dialog = new MapReviewForm(review, service, advancedMode: !simple, simple: simple, recycle: RecycleSample);
        dialog.Disposed += (_, _) =>
        {
            sources.Dispose();
            catalog.Dispose();
        };
        return dialog;
    }

    static async Task CaptureMapDetails(MainForm form, Func<string, Task> shot)
    {
        static T Find<T>(Control owner, string name)
            where T : Control => (T)owner.Controls.Find(name, true).Single();
        async Task Both(string name)
        {
            Size size = form.Size;
            await shot(name);
            form.Size = form.MinimumSize;
            await shot(name + "-minimum");
            form.Size = size;
        }

        form.DiagnosticAdvanced(true);
        form.Size = new Size(1466, 973);
        Find<Button>(form, "MenuAction.LocalMaps").PerformClick();
        var page = (LocalMapsForm)form.DiagnosticWorkspace("LocalMaps")!;
        var grid = Find<WardGrid>(page, "LocalMapsGrid");
        for (int i = 0; i < 150 && (page.IsProcessing || grid.RowCount == 0); i++)
            await Task.Delay(40);
        void SelectFile(string file) =>
            grid.CurrentCell = grid.Rows.Cast<DataGridViewRow>().Single(r => Equals(r.Cells[1].Value, file)).Cells[0];
        SelectFile("River_Crossing_2.0.w3x");
        var picture = Find<PictureBox>(page, "LocalMapPreview");
        for (int i = 0; i < 100 && picture.Image == null; i++)
            await Task.Delay(20);
        if (picture.Image == null)
            throw new IOException("Missing sample map thumbnail.");
        await Both("local-maps");
        Find<Button>(page, "LocalReaderStats").PerformClick();
        await shot("local-maps-reader");
        Find<Button>(page, "LocalReaderStats").PerformClick();
        var selector = Find<WardComboBox>(page, "LocalMapArtwork");
        selector.SelectedIndex = 1;
        var details = Find<WardEvidence>(page, "LocalMapsSelection");
        for (int i = 0; i < 100 && !details.PlainText().Contains("First crossing"); i++)
            await Task.Delay(20);
        if (!details.PlainText().Contains("First crossing"))
            throw new IOException("Missing sample loading text.");
        await shot("local-maps-loading");
        selector.SelectedIndex = 0;
        SelectFile("Battle_Tanks_9.22_Protected.w3x");
        await shot("local-maps-unverified");
        SelectFile("River_Crossing_2.0.w3x");
        Find<Button>(details, "OpenCatalogRelease").PerformClick();
        var catalog = (CatalogWorkspace)form.DiagnosticWorkspace("Catalog")!;
        var entry = Find<WardEvidence>(catalog, "CatalogDetails");
        for (int i = 0; i < 100 && !entry.Document.OfType<EvidenceFile>().Any(); i++)
            await Task.Delay(20);
        if (!entry.Document.OfType<EvidenceFile>().Any())
            throw new IOException("Missing linked sample file.");
        if (!entry.Document.OfType<EvidenceField>().Any(f => f.Label == "Listed by" && f.Value == "Team OZE"))
            throw new IOException("The same publisher should be credited once for a release and its alias.");
        await shot("map-catalogs-verified");
        catalog.Reload("");
        var series = Find<DataGridView>(catalog, "CatalogSeries");
        series.CurrentCell = series
            .Rows.Cast<DataGridViewRow>()
            .Single(r => Equals(r.Cells["Label"].Value, "Legion TD"))
            .Cells[0];
        var maps = Find<DataGridView>(catalog, "CatalogMaps");
        maps.CurrentCell = maps.Rows[0].Cells[0];
        await Both("map-catalogs");
        var stable = maps.Rows.Cast<DataGridViewRow>().First(r => Equals(r.Cells["Version"].Value, "11.4c-hf9"));
        maps.CurrentCell = stable.Cells[0];
        maps.FirstDisplayedScrollingRowIndex = Math.Max(0, stable.Index - 2);
        if (!entry.PlainText().Contains("Latest stable"))
            throw new IOException("The stable release lost its current label.");
        await shot("map-catalogs-stable");
        Find<Button>(form, "MenuAction.Sources").PerformClick();
        var updates = (CatalogWorkspace)form.DiagnosticWorkspace("Sources")!;
        await shot("catalog-update-sources");
        Find<TabControl>(updates, "CatalogUpdateTabs").SelectedIndex = 1;
        var coverage = Find<DataGridView>(updates, "SupportedMaps");
        coverage.CurrentCell = coverage
            .Rows.Cast<DataGridViewRow>()
            .Single(r => Equals(r.Cells["Series"].Value, "Direct Strike"))
            .Cells[0];
        await Both("catalog-direct-strike");
        coverage.CurrentCell = coverage
            .Rows.Cast<DataGridViewRow>()
            .Single(r => Equals(r.Cells["Series"].Value, "DBZ Tribute Reforged"))
            .Cells[0];
        await Both("catalog-reforged");
        coverage.CurrentCell = coverage
            .Rows.Cast<DataGridViewRow>()
            .Single(r => Equals(r.Cells["Series"].Value, "Legion TD"))
            .Cells[0];
        await shot("catalog-legion");
        coverage.CurrentCell = coverage
            .Rows.Cast<DataGridViewRow>()
            .Single(r => Equals(r.Cells["Series"].Value, "Tower Survivors"))
            .Cells[0];
        Find<WardComboBox>(updates, "PublisherFrequency").SelectedItem = CheckSchedule.Hive.Select(720);
        await shot("catalog-hive");
    }

    static void WriteLibraryCaptureFixtures(string state)
    {
        string root = Directory.CreateDirectory(Path.Combine(state, "Sample maps", "Download")).FullName;
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        var scanner = new ScanService(AppContext.BaseDirectory, state);
        foreach (
            var (name, title, scan) in new[]
            {
                ("River_Crossing_2.0.w3x", "|cff60d0ffRiver|r |cffefba5aCrossing|r", ""),
                ("River_Crossing_2.0~1.w3x", "River Crossing 2.0", ""),
                ("Forest.w3m", "Forest Defense", ScanVerdict.KnownPackMatch),
                ("Four_Lanes.w3x", "Four Lanes", ScanVerdict.PartialNoKnownSignatureMatch),
            }
        )
        {
            string path = Path.Combine(root, name);
            bool release = name == "River_Crossing_2.0.w3x";
            WriteLocalMap(path, title, minimap: release);
            if (release)
                AddLibraryFixtureRelease(state, path);
            var file = Task.Run(() => Fingerprints.Hash(path, requiredRoot: root)).GetAwaiter().GetResult();
            catalog.RecordFingerprint(file);
            if (scan.Length > 0)
                catalog.SaveScan(
                    new(
                        file.Sha256,
                        ScanService.EngineVersion,
                        scanner.RulesVersion,
                        scan,
                        scan == ScanVerdict.PartialNoKnownSignatureMatch
                            ? "partial_unreadable_members"
                            : "all_enumerated_live_members",
                        "{}",
                        "Synthetic library report",
                        DateTime.UtcNow,
                        file.Sha1
                    )
                );
        }
        WriteLocalMap(Path.Combine(root, "Uncharted.w3x"), "Uncharted Isles");
        // Show the same stable and preview channels as the bundled catalog in the sample feed.
        using var sample = new OfficialSources(state);
        var legion = sample.Snapshot.Releases.ToList();
        foreach (
            var release in sample.Snapshot.AllReleases.Where(r =>
                r.Name is "Legion_TD_11.4c-hf9_Team_OZE.w3x" or "Legion_TD_11.5-beta5_Team_OZE.w3x"
                && r.AssetUrl.Length > 0
            )
        )
            if (legion.All(r => r.Name != release.Name))
                legion.Add(
                    release with
                    {
                        Version = "v" + release.Version,
                        Prerelease = release.Version.Contains("beta"),
                    }
                );
        File.WriteAllText(
            Path.Combine(state, "official-sources.json"),
            Json.Write(new OfficialSnapshot(DateTime.UtcNow, legion))
        );
        // Demonstrate an announcement without inventing a trusted hash. Preview state only.
        const string page = "https://github.com/dbz-tribute-reforged/dbz-tribute-reforged/releases";
        const string announcement = "Tribute_Reforged_2.1f.w3x";
        var stamp = DateTime.UtcNow.AddMinutes(-5);
        File.WriteAllText(
            Path.Combine(state, "dbz-tribute-reforged-sources.json"),
            Json.Write(
                new OfficialSnapshot(
                    stamp,
                    [
                        new(
                            announcement,
                            "2.1f",
                            "",
                            page + "/tag/v2.1f",
                            page + "/download/v2.1f/" + announcement,
                            101,
                            stamp,
                            false
                        ),
                    ]
                )
            )
        );
    }
}

internal sealed partial class LocalMapsForm
{
    // Exercise the real confirmation with measured sizes, without writing 10 GB of fixture files.
    internal Task ConfirmFixtureSize(long bytes, MapFolderScope? scope = null) =>
        RunWork(token =>
            ConfirmSize(
                new(scope?.Root ?? folder, scope?.IncludeSubfolders ?? recursive.Checked, listedPaths.ToArray(), bytes),
                token
            )
        );

    // Exercise the same batch and virtual-grid entry points without creating thousands of archives.
    internal void CheckLargeLocalFilter(Action<bool, string> check)
    {
        const int count = 5000;
        filter.Text = "Fixture title";
        var paths = Enumerable
            .Range(0, count)
            .Select(i => new MapItem(Path.Combine(folder, $"generated-{i}.w3x"), $"generated-{i}.w3x"))
            .ToArray();
        long before = FilterRowChecks;
        foreach (var batch in paths.Chunk(64))
            ApplyBatch(batch);
        var stamp = new FileStamp("generated", 512, 1, 1);
        foreach (var batch in paths.Chunk(64))
            ApplyBatch(
                batch
                    .Select(row => new MapItem(
                        row.Path,
                        row.RelativePath,
                        new(row.Path, stamp, "Fixture title " + row.RelativePath, "Fixture", 1, "")
                    ))
                    .ToArray()
            );
        check(
            grid.RowCount == count && FilterRowChecks - before == 2 * count,
            "5,000 streamed titles take exactly 10,000 filter checks across discovery and title batches"
        );
        check(
            grid.Columns[FileNameColumn].HeaderCell.SortGlyphDirection == SortOrder.Ascending
                && visiblePaths.SequenceEqual(
                    visiblePaths.OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                ),
            "Local maps defaults to ascending filename across streamed batches"
        );
        filter.Text = "Fixture title generated-42";
        int matches = grid.RowCount;
        before = FilterRowChecks;
        filter.Text += "1";
        check(
            matches > grid.RowCount && grid.RowCount > 0 && FilterRowChecks - before == matches,
            "extending a filter tests only the previously visible rows"
        );
        before = FilterRowChecks;
        ClearFilters();
        check(
            grid.RowCount == listedPaths.Count
                && grid.RowCount >= count
                && FilterRowChecks == before
                && !Controls.Find("LocalMapClearFilter", true).Single().Enabled,
            "clearing a multi-word filter restores the full folder without testing every row again"
        );

        MapItem Item(string path, string name) =>
            new(Path.Combine(folder, path), path, new(Path.Combine(folder, path), stamp, name, "Fixture", 1, ""));
        string[] Names() => visiblePaths.Select(p => inventory[p].RelativePath).ToArray();
        filter.Text = "sortfixture";
        ApplyBatch([
            Item(@"A\sortfixture-c.w3x", "Alpha"),
            Item("sortfixture-b.w3x", ""),
            Item(@"Z\sortfixture-a.w3x", "|cffff0000Beta|r"),
            Item("sortfixture-d.w3x", "alpha"),
        ]);
        check(
            Names()
                .SequenceEqual([
                    @"Z\sortfixture-a.w3x",
                    "sortfixture-b.w3x",
                    @"A\sortfixture-c.w3x",
                    "sortfixture-d.w3x",
                ]),
            "Filename sorts by leaf name across folders"
        );
        grid.CurrentCell = grid.Rows[0].Cells[1];
        grid.Rows[1].Selected = true;
        grid.DiagnosticClickHeader(TitleColumn);
        check(
            Names()
                .SequenceEqual([
                    @"A\sortfixture-c.w3x",
                    "sortfixture-d.w3x",
                    @"Z\sortfixture-a.w3x",
                    "sortfixture-b.w3x",
                ])
                && grid.Columns[TitleColumn].HeaderCell.SortGlyphDirection == SortOrder.Ascending
                && grid.Columns[FileNameColumn].HeaderCell.SortGlyphDirection == SortOrder.None
                && grid.CurrentCellAddress.Y == 2
                && grid.SelectedRows.Count == 2
                && grid.Rows[2].Selected
                && grid.Rows[3].Selected,
            "Plain title order breaks ties by filename and keeps the current and selected paths"
        );
        grid.DiagnosticClickHeader(TitleColumn);
        check(
            Names()[0] == @"Z\sortfixture-a.w3x" && Names()[^1] == "sortfixture-b.w3x",
            "Reversing title order still puts unreadable titles last"
        );
        ApplyBatch([
            Item("sortfixture-b.w3x", "Zebra"),
            Item(@"Z\sortfixture-a.w3x", "Able"),
            Item("sortfixture-e.w3x", "Birch"),
        ]);
        filter.Text += " Zebra";
        check(grid.RowCount == 1 && Names()[0] == "sortfixture-b.w3x", "A newly read title is searchable after moving");
        filter.Text = "sortfixture";
        check(
            Names()
                .Select(Path.GetFileName)
                .SequenceEqual([
                    "sortfixture-b.w3x",
                    "sortfixture-e.w3x",
                    "sortfixture-c.w3x",
                    "sortfixture-d.w3x",
                    "sortfixture-a.w3x",
                ]),
            "Widening a filter preserves descending title order after a mixed batch"
        );
        grid.DiagnosticClickHeader(FileNameColumn);
        grid.DiagnosticClickHeader(FileNameColumn);
        check(
            Names()[0] == "sortfixture-e.w3x" && Names()[^1] == @"Z\sortfixture-a.w3x",
            "A second filename click reverses order"
        );
        filter.Text = "spacefixture";
        ApplyBatch([Item("spacefixture A Z.w3x", "A \u00a0Z"), Item("spacefixture AB.w3x", "AB")]);
        check(Names()[0] == "spacefixture AB.w3x", "Spaces matter by default");
        ignoreSpaces.Checked = true;
        check(Names()[0] == "spacefixture A Z.w3x", "Ignoring spaces keeps descending filename order");
        grid.DiagnosticClickHeader(TitleColumn);
        check(Names()[0] == "spacefixture AB.w3x", "Title sorting also ignores nonbreaking spaces");
        ignoreSpaces.Checked = false;
        check(Names()[0] == "spacefixture A Z.w3x", "Ordinary title sorting is restored");
    }
}
