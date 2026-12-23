using System.Globalization;
using System.Text;
using Wc3.Mpq;

namespace LobbyWatch;

// Compiled into both ends of a private pipe. No object serialization,
// exception text, filesystem instructions or encoded images cross back.
internal enum MapRead : byte
{
    Title,
    Download,
    Preview,
    About,
    Details,
    Loading,
}

internal static class MapReaderProtocol
{
    internal const int Version = 0x4d520002;
    internal const int BatchSize = 64;
    static readonly UTF8Encoding Utf8 = new(false, true);

    internal static void WriteTitle(BinaryWriter output, (string Title, string Source, string HeaderTitle) title)
    {
        output.Write(title.Title);
        output.Write(title.Source);
        output.Write(title.HeaderTitle);
    }

    internal static void WriteDetails(
        BinaryWriter output,
        MpqMapInfo? info,
        (int Width, int Height, byte[] Bgra)? image
    )
    {
        output.Write(info != null);
        if (info != null)
        {
            output.Write(info.Author);
            output.Write(info.Description);
            output.Write(info.Players);
            output.Write(info.Width);
            output.Write(info.Height);
            output.Write(info.LoadingPath);
            output.Write(info.LoadingTitle);
            output.Write(info.LoadingSubtitle);
            output.Write(info.LoadingText);
        }
        output.Write(image.HasValue);
        if (image is { } pixels)
        {
            output.Write(pixels.Width);
            output.Write(pixels.Height);
            output.Write(pixels.Bgra.Length);
            output.Write(pixels.Bgra);
        }
    }

    static InvalidDataException Invalid() => new("Invalid response from the isolated map reader.");

    // BinaryReader.ReadString would trust a length supplied by the child.
    static string Text(BinaryReader input, int limit = 4096, bool title = false)
    {
        int length = input.Read7BitEncodedInt();
        if ((uint)length > 4 * limit)
            throw Invalid();
        byte[] bytes = input.ReadBytes(length);
        if (bytes.Length != length)
            throw Invalid();
        string value = Utf8.GetString(bytes);
        if (value.Length > limit)
            throw Invalid();
        static bool Hidden(char c) => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format;
        if (title && value.Any(Hidden))
            throw Invalid();
        return title ? value : new string(value.Where(c => c is '\r' or '\n' or '\t' || !Hidden(c)).ToArray());
    }

    internal static (string Title, string Source, string HeaderTitle) ReadTitle(BinaryReader input)
    {
        string title = Text(input, 256, true),
            source = Text(input, 16, true),
            header = Text(input, 256, true);
        if (
            source is not ("" or "Map info" or "Map strings" or "Map header")
            || (title.Length == 0) != (source.Length == 0)
        )
            throw Invalid();
        return (title, source, header);
    }

    static bool Flag(BinaryReader input) =>
        input.ReadByte() switch
        {
            0 => false,
            1 => true,
            _ => throw Invalid(),
        };

    internal static (MpqMapInfo? Info, (int Width, int Height, byte[] Bgra)? Image) ReadDetails(
        BinaryReader input,
        MapRead kind
    )
    {
        MpqMapInfo? info = null;
        if (Flag(input))
        {
            if (kind == MapRead.Preview)
                throw Invalid();
            info = new(
                Text(input),
                Text(input),
                Text(input),
                input.ReadInt32(),
                input.ReadInt32(),
                Text(input, 260),
                Text(input),
                Text(input),
                Text(input)
            );
            if ((uint)info.Width > 4096 || (uint)info.Height > 4096 || (info.Width == 0) != (info.Height == 0))
                throw Invalid();
        }
        if (!Flag(input))
            return (info, null);
        int max = kind switch
        {
            MapRead.Loading => 2048,
            MapRead.Details or MapRead.Preview => 512,
            _ => 0,
        };
        int width = input.ReadInt32(),
            height = input.ReadInt32();
        if (width < 1 || width > max || height < 1 || height > max)
            throw Invalid();
        int length = checked(width * height * 4);
        if (input.ReadInt32() != length)
            throw Invalid();
        byte[] bgra = GC.AllocateUninitializedArray<byte>(length);
        input.BaseStream.ReadExactly(bgra);
        return (info, (width, height, bgra));
    }
}
