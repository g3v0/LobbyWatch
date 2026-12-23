using System.Drawing.Imaging;
using System.Text;
using LobbyWatch;
using Microsoft.Web.WebView2.Core;

internal static partial class Program
{
    static void HiveBrowserCapture(string destination)
    {
        string root = Directory.CreateDirectory(Path.GetFullPath(destination)).FullName;
        var images = new List<string>();
        string? failure = null;
        string scratch = Directory.CreateTempSubdirectory("hive-preview-").FullName;
        try
        {
            string maps = Directory.CreateDirectory(Path.Combine(scratch, "Maps")).FullName;
            string sample = Path.Combine(scratch, "Legion_TD_11.4_Team_OZE.w3x");
            File.WriteAllText(sample, "Sample map bytes");
            string hash = Fingerprints.Hash(sample).GetAwaiter().GetResult().Sha256;
            string page = OfficialSources.LegionPage;
            var release = new OfficialRelease(
                Path.GetFileName(sample),
                "11.4",
                hash,
                page + "/tag/11.4",
                page + "/download/11.4/map.w3x",
                1,
                DateTime.UtcNow,
                false
            );
            File.WriteAllText(
                Path.Combine(scratch, "official-sources.json"),
                Json.Write(new OfficialSnapshot(DateTime.UtcNow, [release]))
            );
            using var sources = new OfficialSources(scratch);
            using var catalog = new Catalog(Path.Combine(scratch, "test.sqlite"));
            var service = new MapFolderReview(catalog, sources, ScanService.DefinitionsOnly);
            // Chromium treats repeated script clicks as multiple automatic downloads.
            // Start each scenario fresh, without granting that permission or generating OS input.
            foreach (var scenario in new[] { "unverified", "verified", "cancel" })
            {
                using var form = new HiveMapBrowser(Path.Combine(scratch, scenario), service, new(maps, [], []));
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await form.CheckPreview(scenario, async (name, view) =>
                        {
                            await Task.Delay(180);
                            using var image = new Bitmap(form.Width, form.Height);
                            PaintWindow(form, image);
                            // The Chromium surface lives in a separate process from the WinForms frame.
                            using var stream = new MemoryStream();
                            await view
                                .CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream)
                                .WaitAsync(TimeSpan.FromSeconds(4));
                            stream.Position = 0;
                            using var surface = Image.FromStream(stream);
                            using (var canvas = Graphics.FromImage(image))
                            {
                                var origin = view.PointToScreen(Point.Empty);
                                canvas.DrawImage(
                                    surface,
                                    origin.X - form.Left,
                                    origin.Y - form.Top,
                                    view.Width,
                                    view.Height
                                );
                            }
                            image.Save(Path.Combine(root, name), ImageFormat.Png);
                            images.Add(name);
                        });
                    }
                    catch (Exception error)
                    {
                        failure = error.ToString();
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                Application.Run(form);
                if (failure != null)
                    break;
            }
        }
        catch (Exception error)
        {
            failure = error.ToString();
        }
        finally
        {
            File.WriteAllText(
                Path.Combine(root, "result.json"),
                Json.Write(
                    new
                    {
                        passed = failure == null,
                        images,
                        error = failure,
                        game_access = false,
                        grid_drags = Array.Empty<string>(),
                    }
                )
            );
            // Browser processes release the profile asynchronously after the last window closes.
            for (int attempt = 0; attempt < 10 && Directory.Exists(scratch); attempt++)
            {
                try
                {
                    Directory.Delete(scratch, true);
                }
                catch (IOException)
                {
                    Thread.Sleep(100);
                }
                catch (UnauthorizedAccessException)
                {
                    Thread.Sleep(100);
                }
            }
        }
    }
}

internal sealed partial class HiveMapBrowser
{
    const string SamplePage = "https://www.hiveworkshop.com/threads/sample-map.123/";
    const string SampleLink = "https://www.hiveworkshop.com/bundles/sample-map.123/download?token=sample";
    readonly bool preview;
    bool loaded;

    internal HiveMapBrowser(string scratch, MapFolderReview service, MapReviewResult folder)
        : this(new Uri(SamplePage), service, folder, null)
    {
        dataRoot = scratch;
        preview = true;
    }

    partial void ConfigurePreview(CoreWebView2 view)
    {
        if (!preview)
            return;
        const string html = """
            <!doctype html><meta charset="UTF-8">
            <style>
            body{margin:0;background:#1a1918;color:#eee4d5;font:16px 'Segoe UI';display:grid;place-items:center;min-height:100vh}
            main{width:min(80%,780px);padding:30px;border:1px solid #494036;background:#242321;border-radius:12px}
            section{display:flex;align-items:center;justify-content:space-between;gap:18px;flex-wrap:wrap}
            small{color:#e7b76a;font-weight:bold;letter-spacing:1.7px}h1{margin:12px 0 5px;font:32px Georgia}
            p{margin:0;color:#beb7ad}button{background:#832c19;color:#ffe5a3;font:bold 17px 'Segoe UI';padding:12px 26px;border:1px solid #db9e4b;border-radius:6px}
            </style>
            <main><small>OFFLINE PREVIEW &nbsp; / &nbsp; SAMPLE MAP</small>
            <section><div><h1>River Crossing 2.1</h1><p>Warcraft III &nbsp; · &nbsp; Custom map &nbsp; · &nbsp; .w3x</p></div>
            <button onclick="sample(false)">Download</button></section></main>
            <script>function sample(known) {
                const link = document.createElement('a');
                link.download = known ? 'Legion_TD_11.4_Team_OZE.w3x' : 'River Crossing 2.1.w3x';
                link.href = URL.createObjectURL(new Blob([known ? 'Sample map bytes' : 'Unknown sample']));
                link.click();
            }</script>
            """;
        view.AddWebResourceRequestedFilter(
            "*",
            CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All
        );
        view.WebResourceRequested += (_, e) =>
        {
            bool page = e.Request.Uri == SamplePage;
            e.Response = view.Environment.CreateWebResourceResponse(
                new MemoryStream(Encoding.UTF8.GetBytes(page ? html : "")),
                page ? 200 : 404,
                page ? "OK" : "Missing",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store"
            );
        };
        view.NavigationCompleted += (_, e) => loaded = e.IsSuccess && view.Source == SamplePage;
    }

    static void CheckRoutes()
    {
        var path = new HiveNavigation();
        var bundle = new Uri(SampleLink);
        var delivery = new Uri("https://files.example.org/temporary?signature=sample");
        if (
            !path.Start(bundle, 7, false)
            || !path.Start(delivery, 7, true)
            || path.TakeDownload(delivery.AbsoluteUri) != delivery.Host
            || path.TakeDownload(delivery.AbsoluteUri) != null
            || !path.Start(bundle, 8, false)
            || path.Start(delivery, 9, true)
            || !path.Start(bundle, 10, false)
            || path.Start(new Uri("https://localhost/map.w3x"), 10, true)
            || !path.Start(new Uri(SamplePage), 11, false)
            || path.Start(delivery, 11, true)
            || path.Start(new Uri("https://hiveworkshop.com.example.org/file.w3x"), 12, false)
            || path.Start(new Uri("http://www.hiveworkshop.com/file.w3m"), 13, false)
            || path.TakeDownload("blob:https://elsewhere.example/foo") != null
            || !path.Start(new Uri("https://cdn.hiveworkshop.com/attachments/file.123/"), 14, false)
        )
            throw new InvalidOperationException("Hive navigation boundaries changed.");
    }

    internal async Task CheckPreview(
        string scenario,
        Func<string, Microsoft.Web.WebView2.WinForms.WebView2, Task> capture
    )
    {
        async Task Until(Func<bool> ready, string stage)
        {
            long end = Environment.TickCount64 + 8000;
            while (!ready())
            {
                if (Environment.TickCount64 > end)
                    throw new TimeoutException(stage + " / " + title.Text + " / " + detail.Text);
                await Task.Delay(50);
            }
        }
        async Task Shot(string name)
        {
            if (placeholder.Visible || address.Text.Contains('?'))
                throw new IOException("Missing or invalid browser page");
            foreach (var button in toolbar.Controls.OfType<WardButton>().Concat(actions))
                if (
                    !button.Visible
                    || !button.CanShowText(button.Text, button.Width)
                    || !button.Parent!.ClientRectangle.Contains(button.Bounds)
                )
                    throw new IOException("Clipped button " + button.Text);
            if (actions.Any(b => b.Bounds.IntersectsWith(detail.Bounds) || b.Bounds.IntersectsWith(title.Bounds)))
                throw new IOException("Status overlaps an action");
            await capture(name + ".png", web);
        }

        CheckRoutes();
        await Until(() => loaded, "Load isolated sample");
        if (scenario == "unverified")
            await Shot("01-default");
        Size = new(Dip(1012), Dip(722));
        await web.CoreWebView2.ExecuteScriptAsync(
            scenario == "verified"
                ? "document.querySelector('h1').innerText = 'Legion TD 11.4'; sample(true)"
                : "document.querySelector('button').click()"
        );
        await Until(() => decision != null, "Download prompt");
        if (scenario == "cancel")
        {
            cancel.PerformClick();
            if (
                saved != null
                || decision != null
                || Directory
                    .EnumerateFiles(Path.Combine(dataRoot, "HiveDownloads"), "*", SearchOption.AllDirectories)
                    .Any()
            )
                throw new IOException("Cancel saved a file");
            return;
        }
        if (scenario == "unverified")
            await Shot("02-approve");
        save.PerformClick();
        await Until(() => !Busy, "Check downloaded file");
        if (
            !File.Exists(saved)
            || Path.GetDirectoryName(saved) == nextFolder
            || web.CoreWebView2.Profile.DefaultDownloadFolderPath != nextFolder
            || Directory.EnumerateFileSystemEntries(folder.Root).Any()
        )
            throw new IOException("Expected only a staged file. " + title.Text + " / " + detail.Text);
        if (scenario == "unverified")
        {
            if (sha256 == null || add.Visible || !hash.Visible)
                throw new IOException("Missing unverified result. " + detail.Text);
            Size = MinimumSize;
            await Shot("03-unverified");
        }
        else
        {
            if (!add.Visible || verified == null)
                throw new IOException("Incorrect verified result. " + title.Text + " / " + detail.Text);
            await Shot("04-verified");
        }
    }
}
