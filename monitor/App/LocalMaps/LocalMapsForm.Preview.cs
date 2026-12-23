using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LobbyWatch;

internal sealed partial class LocalMapsForm
{
    bool LoadingScreen => artwork.ChosenIndex == 1;

    internal void SetMapArtwork(MapArtworkMode mode)
    {
        if (mode == imageMode)
            return;
        imageMode = mode;
        UpdatePreview(detailedItem, changeImage: true);
    }

    void UpdatePreview(MapItem? row, bool changeImage = false, bool manual = false)
    {
        var item = row?.Metadata;
        bool automatic =
            imageMode == MapArtworkMode.All
            || imageMode == MapArtworkMode.VerifiedOnly && row?.Analysis?.VerifiedForArtwork == true;
        if (IsDisposed || Disposing || !manual && !changeImage && previewed == item && automatic == autoImage)
            return;
        bool newMap = previewed != item;
        previewed = item;
        autoImage = automatic;
        previewRead?.Cancel();
        if (newMap)
            mapInfo = null;
        if (changeImage && detailedItem != null)
        {
            detailScroll.AutoScrollPosition = Point.Empty;
            ShowDetails(detailedItem, 1, refresh: true);
        }
        var previous = previewImage.Image;
        previewImage.Image = null;
        previous?.Dispose();
        enlarge.Enabled = false;
        previewImage.Cursor = Cursors.Default;
        previewImage.AccessibleName = LoadingScreen ? "Loading screen" : "Map preview";
        previewNote.Text = item == null ? "Select one map" : "Loading…";
        bool includeImage = automatic || manual;
        loadImage.Parent!.Visible = item != null && !includeImage;
        previewNote.Visible = item == null || includeImage;
        if (item == null)
        {
            selectionReport = "Select a map to measure details.";
            UpdateReaderReport();
            return;
        }
        if (!includeImage && !newMap && mapInfo != null)
            return;
        selectionReport = "Waiting for selected map…";
        UpdateReaderReport();
        var cancellation = previewRead = new CancellationTokenSource();
        _ = ReadPreview(item, folder, LoadingScreen, includeImage, defer: !manual && !changeImage, cancellation);
    }

    async Task ReadPreview(
        LocalMapMetadata item,
        string root,
        bool loadingScreen,
        bool includeImage,
        bool defer,
        CancellationTokenSource cancellation
    )
    {
        try
        {
            // Moving through rows with the keyboard should only open the map the selection settles on.
            if (defer)
                await Task.Delay(180, cancellation.Token);
            var result = await Task.Run(
                () => LocalMapInventory.ReadDetails(item, root, loadingScreen, cancellation.Token, includeImage),
                cancellation.Token
            );
            if (cancellation.IsCancellationRequested || IsDisposed || detailedItem?.Metadata != item)
                return;
            if (result == null)
            {
                selectionReport = "Selected file changed. Refresh the folder.";
                UpdateReaderReport();
                mapInfo = null;
                ShowDetails(detailedItem, 1, refresh: true);
                previewNote.Text = "File changed. Refresh to check it again.";
                previewNote.Visible = true;
                return;
            }
            string purpose =
                !includeImage ? "Details"
                : loadingScreen ? "Loading screen"
                : "Map preview";
            selectionReport = $"{purpose}   ·   AppContainer   ·   {Timing(result.Reader)}";
            UpdateReaderReport();
            mapInfo = result.Info;
            ShowDetails(detailedItem, 1, refresh: true);
            if (!includeImage)
                return;
            if (result.Image is not { } preview)
            {
                previewNote.Text = loadingScreen ? "No supported loading image in this map" : "No preview in this map";
                return;
            }
            var bitmap = await Task.Run(() => ToBitmap(preview), cancellation.Token);
            if (cancellation.IsCancellationRequested || IsDisposed || detailedItem?.Metadata != item)
            {
                bitmap.Dispose();
                return;
            }
            previewImage.Image = bitmap;
            previewImage.Cursor = Cursors.Hand;
            enlarge.Enabled = true;
            previewNote.Visible = false;
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
            when (e
                    is IOException
                        or InvalidDataException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or ExternalException
            )
        {
            if (!IsDisposed && !cancellation.IsCancellationRequested)
            {
                selectionReport = "Selected map read failed. No unsandboxed fallback.";
                UpdateReaderReport();
                previewNote.Text = "Map details unavailable";
                previewNote.Visible = true;
            }
        }
        finally
        {
            if (ReferenceEquals(previewRead, cancellation))
                previewRead = null;
            cancellation.Dispose();
        }
    }

    static Bitmap ToBitmap(LocalMapPreview preview)
    {
        var bitmap = new Bitmap(preview.Width, preview.Height, PixelFormat.Format32bppArgb);
        try
        {
            var data = bitmap.LockBits(
                new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.WriteOnly,
                PixelFormat.Format32bppArgb
            );
            try
            {
                int stride = checked(bitmap.Width * 4);
                for (int y = 0; y < bitmap.Height; y++)
                    Marshal.Copy(preview.Bgra, y * stride, data.Scan0 + y * data.Stride, stride);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    void EnlargeImage()
    {
        if (previewImage.Image is not { } image || detailedItem == null)
            return;
        using var copy = (Image)image.Clone();
        using var viewer = new Form
        {
            Text = $"{previewImage.AccessibleName} · {Path.GetFileName(detailedItem.Path)}",
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent,
            KeyPreview = true,
        };
        AppTheme.Window(viewer);
        var work = Screen.FromControl(this).WorkingArea;
        viewer.ClientSize = new(
            Math.Min(work.Width * 4 / 5, Math.Max(image.Width, LogicalToDeviceUnits(720))),
            Math.Min(work.Height * 4 / 5, Math.Max(image.Height, LogicalToDeviceUnits(540)))
        );
        viewer.Controls.Add(
            new PictureBox
            {
                Image = copy,
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Inset,
                SizeMode = PictureBoxSizeMode.Zoom,
                AccessibleName = previewImage.AccessibleName,
            }
        );
        viewer.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                viewer.Close();
        };
        viewer.ShowDialog(this);
    }
}
