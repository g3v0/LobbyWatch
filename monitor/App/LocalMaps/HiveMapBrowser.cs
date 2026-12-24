using System.Diagnostics;
using LobbyWatch;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

/// <summary>User-driven Hive downloads. No web content or profile data is passed to the catalog clients.</summary>
internal sealed partial class HiveMapBrowser : Form
{
    readonly MapFolderReview service;
    readonly MapReviewResult folder;
    readonly string? expected;
    readonly WebView2 web = new() { AllowExternalDrop = false, DefaultBackgroundColor = AppTheme.Inset };
    readonly HiveNavigation navigation = new();
    readonly CancellationTokenSource closing = new();
    readonly string dataRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LobbyWatch"
    );
    Uri currentPage;
    Action<bool>? decision;
    long lastUpdate,
        lastProgress,
        receivedBytes,
        transferLimit;
    readonly System.Windows.Forms.Timer watchdog = new() { Interval = 1000 };
    DriveInfo? stagingDrive;
    string? stoppedTransfer;
    CoreWebView2DownloadOperation? transfer;
    CheckedDownload? verified;
    HiveDownload? hiveDownload;
    HiveMapBundle? bundle;
    string nextFolder = "";
    string? saved,
        sha256;
    bool checking,
        copying,
        starting;
    bool Busy => decision != null || transfer != null || checking || copying;
    public string? InstalledHash { get; private set; }
    internal bool CatalogChanged { get; private set; }
    internal bool InstalledFromHive => InstalledHash != null && verified?.TrustedFromHive == true;

    internal static bool Supports(Uri uri) => HiveNavigation.Page(uri);

    internal HiveMapBrowser(Uri page, MapFolderReview service, MapReviewResult folder, string? expected)
    {
        if (!Supports(page))
            throw new ArgumentException("Choose a Hive Workshop page.");
        currentPage = page;
        this.service = service;
        this.folder = folder;
        this.expected = expected;
        CreateLayout();
        watchdog.Tick += (_, _) => CheckTransfer(checkDisk: true);
        Shown += async (_, _) => await StartBrowser();
    }

    void OpenOutside(string location)
    {
        try
        {
            Process.Start(new ProcessStartInfo(location) { UseShellExecute = true });
        }
        catch (Exception)
        {
            detail.Text = "Couldn’t open the location. Check your Windows defaults.";
        }
    }

    void GoBack()
    {
        if (web.CoreWebView2 is { CanGoBack: true } view)
            view.GoBack();
    }

    async Task ReloadPage()
    {
        if (starting || Busy)
            return;
        if (saved == null)
            Idle();
        if (web.CoreWebView2 is not { } view)
            await StartBrowser();
        else if (view.Source == currentPage.AbsoluteUri)
            view.Reload();
        else
            view.Navigate(currentPage.AbsoluteUri);
    }

    // The capture build supplies an isolated profile and local responses before the first navigation.
    partial void ConfigurePreview(CoreWebView2 view);

    async Task StartBrowser()
    {
        starting = true;
        reload.Enabled = false;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(dataRoot, "HiveBrowser")
            );
            if (closing.IsCancellationRequested)
                return;
            await web.EnsureCoreWebView2Async(environment);
            if (closing.IsCancellationRequested)
                return;
            var view = web.CoreWebView2;
            PrepareDownloadFolder(view);
            view.Settings.AreHostObjectsAllowed = false;
            view.Settings.IsWebMessageEnabled = false;
            view.Settings.AreDefaultContextMenusEnabled = false;
            view.Settings.IsStatusBarEnabled = false;
            view.Settings.IsPasswordAutosaveEnabled = false;
            view.Settings.IsGeneralAutofillEnabled = false;
            view.PermissionRequested += (_, e) =>
            {
                e.SavesInProfile = false;
                e.State = CoreWebView2PermissionState.Deny;
                if (e.PermissionKind == CoreWebView2PermissionKind.MultipleAutomaticDownloads && !Busy && saved == null)
                    Warning(
                        "Hive requested several downloads",
                        "Choose one map at a time. Reload the page to try again."
                    );
            };
            view.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            string? clickedPopup = null;
            view.NavigationStarting += (_, e) =>
            {
                bool clicked = e.IsUserInitiated || e.Uri == clickedPopup;
                clickedPopup = null;
                Uri? origin =
                    clicked
                    && Uri.TryCreate(view.Source, UriKind.Absolute, out var document)
                    && HiveMapPage.Find(document) == HiveMapPage.Find(currentPage)
                        ? document
                        : null;
                if (
                    !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)
                    || !navigation.Start(uri, e.NavigationId, e.IsRedirected, origin)
                )
                {
                    e.Cancel = true;
                    Blocked(uri);
                    return;
                }
                // Delivery redirects may return an attachment, never an interactive page.
                view.Settings.IsScriptEnabled = Supports(uri);
            };
            view.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (!e.IsUserInitiated)
                    return;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && HiveNavigation.CanOpen(uri))
                {
                    string openedFrom = view.Source;
                    BeginInvoke(() =>
                    {
                        if (closing.IsCancellationRequested || openedFrom != view.Source)
                            return;
                        clickedPopup = uri.AbsoluteUri;
                        view.Navigate(uri.AbsoluteUri);
                    });
                }
                else
                    Blocked(uri);
            };
            view.ContentLoading += (_, _) =>
            {
                navigation.Reset();
                if (Uri.TryCreate(view.Source, UriKind.Absolute, out var uri) && Supports(uri))
                {
                    web.Visible = true;
                    placeholder.Visible = false;
                    currentPage = uri;
                    SetAddress();
                    if (!Busy && saved == null)
                        Idle();
                    return;
                }
                // A handoff which commits HTML instead of starting a download is over.
                web.Visible = false;
                placeholder.Text = "Hive didn’t return a map. Reload the map page or open it in your browser.";
                placeholder.Visible = true;
                view.Stop();
                Blocked(uri);
            };
            view.NavigationCompleted += async (_, e) =>
            {
                if (e.IsSuccess && view.Source == currentPage.AbsoluteUri && HiveMapPage.Find(currentPage) is { } page)
                    await HighlightDownload(view, page);
                if (
                    !e.IsSuccess
                    && !Busy
                    && saved == null
                    && e.WebErrorStatus
                        is not (
                            CoreWebView2WebErrorStatus.OperationCanceled
                            or CoreWebView2WebErrorStatus.ConnectionAborted
                        )
                )
                    Warning("Hive couldn’t load this page", "Try Reload or Open in browser.");
            };
            view.HistoryChanged += (_, _) => back.Enabled = view.CanGoBack;
            view.DownloadStarting += DownloadStarting;
            ConfigurePreview(view);
            view.Navigate(currentPage.AbsoluteUri);
        }
        catch (Exception)
        {
            if (closing.IsCancellationRequested)
                return;
            placeholder.Visible = true;
            placeholder.Text = "Hive couldn’t open here. Try Reload or Open in browser.";
            Warning(
                "The embedded browser is unavailable",
                "Save the map in your browser, then use Check download in Folder check."
            );
        }
        finally
        {
            starting = false;
            if (!closing.IsCancellationRequested)
                reload.Enabled = true;
        }
    }

    // Chromium chooses a unique suggested name before DownloadStarting fires. Set
    // the profile's default first and rotate it after binding the current transfer.
    void PrepareDownloadFolder(CoreWebView2 view)
    {
        string root = Path.Combine(dataRoot, "HiveDownloads");
        Directory.CreateDirectory(root);
        MapFolderReview.ValidateRoot(root);
        nextFolder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        view.Profile.DefaultDownloadFolderPath = nextFolder;
    }

    static async Task HighlightDownload(CoreWebView2 view, HiveMapPage page)
    {
        // No ad text matching, synthetic clicks, iframe access or page data returned.
        // A challenge or a different layout simply has no matching link.
        try
        {
            await view.ExecuteScriptAsync(
                $$"""
                (() => {
                    if (location.origin + location.pathname.replace(/\/$/, '') !== {{Json.Write(
                    page.Source.TrimEnd('/')
                )}}) return;
                    const candidates = [...document.querySelectorAll('a[href]')].filter(anchor => {
                        const url = new URL(anchor.href, location.href);
                        return url && url.origin === location.origin &&
                            url.pathname.replace(/\/$/, '') === {{Json.Write(page.BundlePath)}} &&
                            url.searchParams.get('token') && anchor.getClientRects().length &&
                            !anchor.closest('aside.advertisement');
                    });
                    if (candidates.length !== 1) return;
                    const link = candidates[0];
                    link.style.outline = '3px solid #82caff';
                    link.style.outlineOffset = '5px';
                    link.style.borderRadius = '6px';
                    link.scrollIntoView({block:'center',inline:'nearest',behavior:'instant'});
                })()
                """
            );
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        { /* Closing or navigating away must not interrupt the browser. */
        }
    }

    void Blocked(Uri? uri)
    {
        if (Busy || saved != null || uri == null || uri.Scheme == "about")
            return;
        string host = uri.Scheme is "https" or "http" ? uri.IdnHost : "External link";
        Warning($"Couldn’t open {host} here", "Try Legacy download on Hive or use Open in browser.");
    }

    void DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true;
        if (Busy || !web.Visible || closing.IsCancellationRequested)
        {
            e.Cancel = true;
            return;
        }
        string? source = navigation.TakeDownload(e.DownloadOperation.Uri, out var hive);
        string leaf = Path.GetFileName(e.ResultFilePath);
        if (hive != null && !string.Equals(leaf, hive.Name, StringComparison.OrdinalIgnoreCase))
        {
            // Keep real parenthesized names. Only undo Chromium's suffix when the
            // exact, independently supplied attachment name confirms a collision.
            if (hive.MatchesNumberedCopy(leaf))
                leaf = hive.Name;
            else
                hive = null;
        }
        if (hive != null)
            leaf = hive.Name;
        if (
            source == null
            || (!PathPolicy.IsMap(leaf) && hive?.IsArchive != true)
            || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || leaf.Length > 180
            || leaf.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
        )
        {
            e.Cancel = true;
            Warning(
                source == null ? "Couldn’t confirm the download source" : "Choose a .w3x or .w3m map",
                "Try Legacy download on Hive or save the file in your browser."
            );
            return;
        }
        transferLimit = hive?.IsArchive == true ? HiveMapBundle.ArchiveLimit : HiveMapBundle.StandaloneLimit;
        if (e.DownloadOperation.TotalBytesToReceive is ulong size && size > (ulong)transferLimit)
        {
            e.Cancel = true;
            Warning("Download too large", "Choose a smaller file.");
            return;
        }
        // A web page can request a file without a click. Wait for approval in native UI.
        var deferral = e.GetDeferral();
        decision = accept =>
        {
            decision = null;
            try
            {
                if (accept)
                    StartDownload(e, leaf, hive);
                else
                {
                    e.Cancel = true;
                    if (!closing.IsCancellationRequested)
                        ShowResult();
                }
            }
            catch (Exception)
            {
                e.Cancel = true;
                Detach();
                Warning("Couldn’t save the download", "Check available space or save the map in your browser.");
            }
            finally
            {
                deferral.Complete();
            }
        };
        Status(
            "Download " + leaf + "?",
            hive?.IsArchive == true ? "Choose a version after download. Checking can save trust on this PC."
                : hive == null ? source + "   ·   Saved outside Warcraft III until you approve a verified copy."
                : source + "   ·   New versions will be trusted on this PC.",
            WardIcon.File,
            AppTheme.Info,
            cancel,
            save
        );
    }

    void CancelDownload()
    {
        if (decision != null)
            decision(false);
        else
            transfer?.Cancel();
    }

    void StartDownload(CoreWebView2DownloadStartingEventArgs e, string leaf, HiveDownload? hive)
    {
        string staging = nextFolder;
        Directory.CreateDirectory(staging);
        MapFolderReview.ValidateRoot(staging);
        stagingDrive = new DriveInfo(staging);
        if (
            !HiveMapBundle.WithinBudget(
                transferLimit,
                e.DownloadOperation.BytesReceived,
                e.DownloadOperation.TotalBytesToReceive,
                stagingDrive.AvailableFreeSpace
            )
        )
            throw new IOException("Download exceeds available space or file size limit.");
        string path = Path.Combine(staging, leaf);
        if (
            Path.Exists(path)
            || !(
                hive?.IsArchive == true ? PathPolicy.IsWithin(path, staging) : LocalMapPaths.IsCandidate(path, staging)
            )
        )
            throw new IOException("Invalid download filename.");
        e.ResultFilePath = path;
        PrepareDownloadFolder(web.CoreWebView2);
        bundle?.Dispose();
        bundle = null;
        hiveDownload = hive;
        verified = null;
        sha256 = saved = null;
        stoppedTransfer = null;
        receivedBytes = 0;
        lastProgress = Environment.TickCount64;
        transfer = e.DownloadOperation;
        watchdog.Start();
        transfer.StateChanged += StateChanged;
        transfer.BytesReceivedChanged += Received;
        Status("Downloading " + leaf, "Waiting for Hive…", WardIcon.File, AppTheme.Info, cancel);
        UpdateProgress(transfer);
    }

    bool CheckTransfer(bool checkDisk)
    {
        if (transfer is not { } active || stoppedTransfer != null)
            return false;
        try
        {
            long now = Environment.TickCount64;
            long received = active.BytesReceived;
            if (received > receivedBytes)
            {
                receivedBytes = received;
                lastProgress = now;
            }
            if (
                !HiveMapBundle.WithinBudget(
                    transferLimit,
                    received,
                    active.TotalBytesToReceive,
                    checkDisk ? stagingDrive!.AvailableFreeSpace : long.MaxValue
                )
            )
                stoppedTransfer = "The transfer exceeded its size or free-space limit.";
            else if (now - lastProgress >= 60000)
                stoppedTransfer = "No data arrived for a minute.";
            else
                return true;
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            stoppedTransfer = "Could not check transfer progress or free space.";
        }
        watchdog.Stop();
        try
        {
            active.Cancel();
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Detach();
            Warning("Could not cancel the transfer", "Close the Hive browser and check the download folder.");
        }
        return false;
    }

    void Received(object? sender, object e)
    {
        if (!CheckTransfer(checkDisk: false))
            return;
        if (Environment.TickCount64 - lastUpdate < 250)
            return;
        lastUpdate = Environment.TickCount64;
        if (transfer is { } current)
            UpdateProgress(current);
    }

    void UpdateProgress(CoreWebView2DownloadOperation current)
    {
        long received = current.BytesReceived;
        string size = $"{received / 1048576d:N1} MB";
        if (current.TotalBytesToReceive is ulong total && total > 0)
        {
            double fraction = Math.Clamp((double)received / total, 0, 1);
            progress.Style = ProgressBarStyle.Continuous;
            progress.Value = (int)Math.Round(fraction * progress.Maximum);
            progress.Visible = true;
            size += $" of {total / 1048576d:N1} MB   ·   {fraction:P0}";
        }
        else
        {
            progress.Style = ProgressBarStyle.Marquee;
            progress.Visible = true;
        }
        detail.Text = size;
    }

    void Detach()
    {
        if (transfer is not { } active)
            return;
        watchdog.Stop();
        transfer = null;
        active.StateChanged -= StateChanged;
        active.BytesReceivedChanged -= Received;
    }

    async void StateChanged(object? sender, object e)
    {
        if (transfer is not { } current || current.State == CoreWebView2DownloadState.InProgress)
            return;
        Detach();
        if (closing.IsCancellationRequested)
            return;
        if (stoppedTransfer != null)
        {
            Warning("Download stopped", stoppedTransfer);
            return;
        }
        if (current.State != CoreWebView2DownloadState.Completed)
        {
            if (current.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled)
                Idle();
            else
                Warning("Download interrupted", "No map was added. Try downloading again or use Open in browser.");
            return;
        }
        string path = saved = current.ResultFilePath;
        checking = true;
        Status("Checking publisher records…", Path.GetFileName(path), WardIcon.Guard, AppTheme.Info);
        var token = closing.Token;
        try
        {
            if (new FileInfo(path).Length > transferLimit)
                throw new IOException("The downloaded file exceeds the size limit.");
            if (hiveDownload is { IsArchive: true } download)
            {
                var opened = await Task.Run(() => download.OpenBundle(path), token);
                if (token.IsCancellationRequested)
                {
                    opened.Dispose();
                    return;
                }
                bundle = opened;
                ShowResult();
                return;
            }
            await CheckMap(path, hiveDownload, token);
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Warning("Couldn’t check the download", error.Message, show);
        }
        finally
        {
            checking = false;
        }
    }

    void ChooseVersion()
    {
        if (Busy || bundle == null)
            return;
        var menu = new ContextMenuStrip { AccessibleName = "Xnd Hero Siege versions" };
        foreach (string name in bundle.Names.OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase))
            menu.Items.Add(name, null, async (_, _) => await CheckVersion(name));
        menu.Closed += (_, _) =>
        {
            if (IsHandleCreated)
                BeginInvoke(new Action(menu.Dispose));
            else
                menu.Dispose();
        };
        menu.Show(choose, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
    }

    async Task CheckVersion(string name)
    {
        if (Busy || bundle is not { } selected)
            return;
        if (
            MessageBox.Show(
                this,
                $"Check {name}?\n\nIf the map qualifies, LobbyWatch will save trust for this exact file in My catalog, even if you skip copying it. You can remove the entry there later.",
                "Check and trust Hive map",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2
            ) != DialogResult.OK
            || closing.IsCancellationRequested
            || bundle != selected
        )
            return;
        checking = true;
        bundle = null;
        var token = closing.Token;
        try
        {
            Status("Extracting and checking the selected map…", name, WardIcon.Guard, AppTheme.Info);
            var map = await Task.Run(() => selected.ExtractAsync(name, token), token);
            if (token.IsCancellationRequested)
                return;
            saved = map.Path;
            await CheckMap(map.Path, map.Receipt, token);
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                Warning("Couldn’t check the selected map", error.Message, show);
        }
        finally
        {
            selected.Dispose();
            checking = false;
        }
    }

    async Task CheckMap(string path, HiveDownload? receipt, CancellationToken token)
    {
        try
        {
            var file = await Task.Run(() => service.CheckDownloadAsync(folder, path, expected, token, receipt), token);
            if (token.IsCancellationRequested)
                return;
            CatalogChanged |= receipt != null;
            verified = file;
            sha256 = file.File.Sha256;
            ShowResult();
        }
        catch (MissingPublisherHashException missing)
        {
            if (token.IsCancellationRequested)
                return;
            sha256 = missing.Sha256;
            ShowResult();
        }
    }

    void ShowResult()
    {
        if (saved == null)
            Idle();
        else if (bundle != null)
            Status(
                "Choose an Xnd Hero Siege map",
                "Checking can save local trust before you copy the map.",
                WardIcon.Map,
                AppTheme.Info,
                show,
                choose
            );
        else if (verified is { } file)
        {
            if (Path.Exists(file.Destination))
                Warning(
                    "A file with this name already exists",
                    file.TrustedFromHive
                        ? "Nothing replaced. Trust saved in My catalog. Remove the entry there to revoke it."
                        : "Nothing was replaced. Review " + file.Destination,
                    show,
                    hash
                );
            else if (file.TrustedFromHive)
                Status(
                    "Trusted from Hive   ·   " + file.Name,
                    "Publisher hash pending. Remove the entry in My catalog to revoke trust.",
                    WardIcon.Check,
                    AppTheme.Info,
                    show,
                    hash,
                    add
                );
            else
                Status(
                    "Publisher hash matched   ·   " + file.Name,
                    "Ready to copy to " + folder.Root,
                    WardIcon.Check,
                    AppTheme.Good,
                    show,
                    add
                );
        }
        else if (sha256 != null)
            Warning(
                "No matching publisher hash",
                Path.GetFileName(saved) + "   ·   Saved outside Warcraft III",
                show,
                hash
            );
        else
            Warning("Couldn’t verify " + Path.GetFileName(saved), "Saved outside Warcraft III.", show);
    }

    async Task Install()
    {
        if (verified is not { } file || Busy)
            return;
        copying = true;
        add.Enabled = false;
        try
        {
            string basis = file.TrustedFromHive
                ? "Trusted on this PC from Hive. Publisher hash pending."
                : "Publisher hash matched.";
            if (
                MessageBox.Show(
                    this,
                    $"{basis}\n\nCopy this file to {file.Destination}?\n\nSHA-256\n{file.File.Sha256}\n\nThe download will be kept. No file will be overwritten.",
                    "Add map to Warcraft III",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                ) != DialogResult.OK
            )
                return;
            Status("Rechecking and copying the map…", file.Destination, WardIcon.Guard, AppTheme.Info);
            await Task.Run(() => service.CopyDownloadAsync(folder, file, closing.Token));
            InstalledHash = file.File.Sha256;
        }
        catch (Exception error)
        {
            Warning("Couldn’t add this map", error.Message, show);
        }
        finally
        {
            copying = false;
            add.Enabled = true;
        }
        if (InstalledHash != null)
            Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (copying)
            e.Cancel = true;
        base.OnFormClosing(e);
        if (e.Cancel)
            return;
        closing.Cancel();
        decision?.Invoke(false);
        var active = transfer;
        Detach();
        active?.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            closing.Cancel();
            watchdog.Dispose();
            bundle?.Dispose();
            closing.Dispose();
        }
        base.Dispose(disposing);
    }
}
