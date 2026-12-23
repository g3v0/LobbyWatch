using System.Globalization;
using System.Text;

namespace Wc3.Mpq;

/// <summary>Text supplied by the map author. These fields are never used for verification.</summary>
public sealed record MpqMapInfo(
    string Author,
    string Description,
    string Players,
    int Width,
    int Height,
    string LoadingPath,
    string LoadingTitle,
    string LoadingSubtitle,
    string LoadingText
);

public sealed partial class MpqArchive
{
    private const int MapTextLimit = 4096;

    // Separate from title indexing. Only the selected image is decoded, and an
    // unreadable W3I or WTS must not prevent the ordinary minimap from appearing.
    public static (MpqMapInfo? Info, (int Width, int Height, byte[] Bgra)? Image) ReadMapDetails(
        Stream file,
        ushort locale,
        bool loadingScreen,
        CancellationToken token = default,
        Func<byte[], int, int, byte[]?>? decodeJpeg = null,
        bool includeImage = true
    )
    {
        token.ThrowIfCancellationRequested();
        MpqMapInfo? info = null;
        try
        {
            using var archive = OpenMetadata(file, StringTableLimit, token);
            try
            {
                info = archive.ReadInfo(locale, token);
            }
            catch (Exception e) when (e is MpqException or EndOfStreamException or OverflowException) { }
            if (!includeImage)
                return (info, null);
            var image = loadingScreen
                ? archive.LoadingImage(info?.LoadingPath ?? "", locale, token, decodeJpeg)
                : archive.PreviewImage(locale, token, decodeJpeg);
            return (info, image);
        }
        catch (Exception e) when (e is MpqException or EndOfStreamException or OverflowException)
        {
            return (info, null);
        }
    }

    private MpqMapInfo? ReadInfo(ushort locale, CancellationToken token)
    {
        if (MetadataEntry("war3map.w3i", locale, TitleMemberLimit) is not { } entry)
            return null;
        byte[] data = Read(entry);
        if (data.Length < 12)
            return null;
        uint version = Word(data);
        if (version is < 18 or (> 33 and not 39))
            return null;
        int pos = version >= 27 ? MapInfoBuildHeaderBytes : 12;
        string Next()
        {
            if (pos >= data.Length)
                return "";
            int start = pos;
            int length = data.AsSpan(start).IndexOf((byte)0);
            if (length < 0)
            {
                pos = data.Length;
                return "";
            }
            pos += length + 1;
            if (length > 4 * MapTextLimit)
                return "";
            try
            {
                return TitleEncoding.GetString(data, start, length).Trim();
            }
            catch (DecoderFallbackException)
            {
                return "";
            }
        }

        _ = Next(); // Title was read and indexed separately.
        string author = Next(),
            description = Next(),
            players = Next();
        int width = 0,
            height = 0;
        string path = "",
            title = "",
            subtitle = "",
            text = "";
        // Camera bounds, camera margins, playable dimensions, flags, tileset,
        // loading background and, since v39, the race HUD.
        if (data.Length - pos >= 65)
        {
            uint w = Word(data, pos + 48),
                h = Word(data, pos + 52);
            if (w is > 0 and <= 4096 && h is > 0 and <= 4096)
                (width, height) = ((int)w, (int)h);
            pos += version >= 39 ? 69 : 65;
            if (version >= 23)
                path = Next();
            text = Next();
            title = Next();
            subtitle = Next();
        }

        static bool Reference(string value, out int id)
        {
            id = 0;
            return IsStringReference(value)
                && int.TryParse(
                    value.AsSpan(TriggerStringPrefix.Length),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out id
                );
        }
        Dictionary<int, string?> fields = [];
        foreach (string value in new[] { author, description, players, title, subtitle, text })
            if (Reference(value, out int id))
                fields.TryAdd(id, null);
        if (fields.Count > 0)
        {
            try
            {
                if (MetadataEntry("war3map.wts", locale, StringTableLimit) is { } table)
                    ReadStrings(Read(table), fields, true, token, paragraphs: true);
            }
            catch (Exception e) when (e is MpqException or EndOfStreamException or OverflowException) { }
        }
        string ResolveText(string value)
        {
            if (IsStringReference(value))
                value = Reference(value, out int id) ? fields[id] ?? "" : "";
            return value.Length <= MapTextLimit ? value : "";
        }
        return new(
            ResolveText(author),
            ResolveText(description),
            ResolveText(players),
            width,
            height,
            path.Length <= 260 ? path : "",
            ResolveText(title),
            ResolveText(subtitle),
            ResolveText(text)
        );
    }

    private (int Width, int Height, byte[] Bgra)? LoadingImage(
        string path,
        ushort locale,
        CancellationToken token,
        Func<byte[], int, int, byte[]?>? decodeJpeg
    )
    {
        // Only MPQ member lookups. Never open a path from a map on the filesystem.
        int remaining = 16 * 1024 * 1024;
        (int Width, int Height, byte[] Bgra)? Texture(string name, int edge = 2048)
        {
            int limit = Math.Min(remaining, edge == 512 ? 2 * 1024 * 1024 : 8 * 1024 * 1024);
            if (limit <= 0 || MetadataEntry(name, locale, limit) is not { } member)
                return null;
            remaining -= (int)Math.Max(member.PackedSize, member.Size);
            return ReadImage(name, locale, limit, edge, decodeJpeg, token);
        }

        if (path.Length > 0 && path.All(char.IsAscii) && !path.Any(char.IsControl))
        {
            path = path.Replace('/', '\\');
            int dot = path.LastIndexOf('.');
            if (
                dot > 0
                && path[(dot + 1)..].ToLowerInvariant() is "tga" or "blp" or "dds"
                && Texture(path) is { } direct
            )
                return direct;
        }
        foreach (string prefix in new[] { "", @"war3mapImported\", @"war3Imported\" })
        foreach (string extension in new[] { ".blp", ".tga", ".dds" })
        {
            foreach (string stem in new[] { "FullScreen", "LoadingScreen", "war3mapLoadingScreen" })
                if (Texture(prefix + stem + extension) is { } image)
                    return image;

            // Standard four-texture loading model. All four parts must be present
            // and fit exactly before showing any of the artwork.
            if (
                Texture(prefix + "LoadingScreenTL" + extension, 512) is not { Width: 512, Height: 512 } tl
                || Texture(prefix + "LoadingScreenTR" + extension, 512) is not { Width: 512, Height: 512 } tr
                || Texture(prefix + "LoadingScreenBL" + extension, 512) is not { Width: 512, Height: 256 } bl
                || Texture(prefix + "LoadingScreenBR" + extension, 512) is not { Width: 512, Height: 256 } br
            )
                continue;
            byte[] pixels = new byte[1024 * 768 * 4];
            for (int y = 0; y < 768; y++)
            {
                token.ThrowIfCancellationRequested();
                int start = (y % 512) * 2048;
                (y < 512 ? tl : bl).Bgra.AsSpan(start, 2048).CopyTo(pixels.AsSpan(y * 4096));
                (y < 512 ? tr : br).Bgra.AsSpan(start, 2048).CopyTo(pixels.AsSpan(y * 4096 + 2048));
            }
            return (1024, 768, pixels);
        }
        return null;
    }
}
