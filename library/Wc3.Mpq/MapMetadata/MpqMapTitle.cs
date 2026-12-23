using System.Globalization;
using System.Text;

namespace Wc3.Mpq;

public sealed partial class MpqArchive
{
    private const int TitleMemberLimit = 512 * 1024;
    private const int StringTableLimit = 8 * 1024 * 1024;
    private const int StringTablePrefix = 16 * 1024;
    private const int MaxTitleCharacters = 256;
    private const int TitleBytesWithTerminator = 1025;
    private const int MapInfoBuildHeaderBytes = 28;
    private const string TriggerStringPrefix = "TRIGSTR_";
    private static readonly UTF8Encoding TitleEncoding = new(false, true);

    /// <summary>Reads a display name only. No listfile, script, preview, key recovery or archive-wide extraction.</summary>
    public static (string Title, string Source) ReadMapTitle(
        Stream file,
        ushort locale,
        CancellationToken token = default
    )
    {
        var (title, source, _) = ReadMapTitles(file, locale, token);
        return (title, source);
    }

    /// <summary>Prefer the map info name. A reused HM3W prefix may still name an older release.</summary>
    public static (string Title, string Source, string HeaderTitle) ReadMapTitles(
        Stream file,
        ushort locale,
        CancellationToken token = default
    )
    {
        token.ThrowIfCancellationRequested();
        Span<byte> start = stackalloc byte[512];
        file.Position = 0;
        int size = (int)Math.Min(start.Length, file.Length);
        file.ReadExactly(start[..size]);
        string header =
            size > 8 && start.StartsWith("HM3W"u8) && Word(start, 4) == 0 ? ReadTitleString(start[8..size]) : "";
        if (!start[..size].StartsWith("MPQ\x1A"u8) && !start[..size].StartsWith("HM3W"u8))
            return ("", "", "");

        bool headerReference = IsStringReference(header);
        string headerTitle = headerReference ? "" : header;
        if (size == file.Length && start[..size].StartsWith("HM3W"u8))
            return (headerTitle, headerTitle.Length > 0 ? "Map header" : "", headerTitle);

        try
        {
            using var archive = OpenMetadata(file, StringTableLimit, token);

            byte[]? strings = null;
            string FromTable(string reference)
            {
                if (
                    !int.TryParse(
                        reference.AsSpan(TriggerStringPrefix.Length),
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out int id
                    )
                )
                    return "";
                try
                {
                    var table = archive.MetadataEntry("war3map.wts", locale, StringTableLimit);
                    if (table == null)
                        return "";
                    strings ??= archive.ReadMember(table, StringTablePrefix);
                    string? title = StringTableTitle(strings, id, strings.Length == table.Size, token);
                    if (title != null)
                        return title;
                    strings = archive.Read(table);
                    return StringTableTitle(strings, id, true, token) ?? "";
                }
                catch (Exception e)
                    when (e is MpqException or DecoderFallbackException or OverflowException or EndOfStreamException)
                {
                    strings = [];
                    return "";
                }
            }

            string name = archive.MapInfoName(locale);
            bool infoReference = IsStringReference(name);
            string title = infoReference ? FromTable(name) : name;
            if (headerReference)
                headerTitle = header.Equals(name, StringComparison.OrdinalIgnoreCase) ? title : FromTable(header);
            if (title.Length > 0)
                return (title, infoReference ? "Map strings" : "Map info", headerTitle);
        }
        catch (Exception e)
            when (e is MpqException or EndOfStreamException or OverflowException or DecoderFallbackException)
        {
            // An unsupported archive can still have a usable literal header.
        }
        if (headerTitle.Length == 0)
            return ("", "", "");
        return (headerTitle, headerReference ? "Map strings" : "Map header", headerTitle);
    }

    private string MapInfoName(ushort locale)
    {
        try
        {
            var entry = MetadataEntry("war3map.w3i", locale, TitleMemberLimit);
            if (entry == null)
                return "";
            byte[] info = ReadMember(entry, MapInfoBuildHeaderBytes + TitleBytesWithTerminator);
            if (info.Length < 5)
                return "";
            // W3I stores the editor fields from v16 and the four-part game build from v27.
            int offset = Word(info) switch
            {
                < 16 => 4,
                < 27 => 12,
                <= 33 or 39 => MapInfoBuildHeaderBytes,
                _ => -1,
            };
            return offset < 0 || offset >= info.Length ? "" : ReadTitleString(info.AsSpan(offset));
        }
        catch (MpqException)
        {
            return "";
        } // A header reference can still resolve through WTS.
    }

    private MpqMember? MetadataEntry(string name, ushort locale, int byteLimit)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(name);
        MpqMember? match = locale == 0 ? null : Resolve(name, bytes, locale: locale);
        match ??= Find(name);
        return match != null && match.PackedSize <= byteLimit && match.Size <= byteLimit ? match : null;
    }

    private static bool IsStringReference(string name) =>
        name.StartsWith(TriggerStringPrefix, StringComparison.OrdinalIgnoreCase);

    private static string ReadTitleString(ReadOnlySpan<byte> bytes)
    {
        bytes = bytes[..Math.Min(bytes.Length, TitleBytesWithTerminator)];
        int end = bytes.IndexOf((byte)0);
        if (end <= 0)
            return "";
        try
        {
            return DisplayTitle(TitleEncoding.GetString(bytes[..end]));
        }
        catch (DecoderFallbackException)
        {
            return "";
        }
    }

    private static string DisplayTitle(string value)
    {
        if (
            value.Length > MaxTitleCharacters
            || value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
        )
            return "";
        return value.Trim();
    }

    // Null requests the rest of the table. An empty title is a completed lookup.
    private static string? StringTableTitle(byte[] bytes, int id, bool complete, CancellationToken token)
    {
        Dictionary<int, string?> fields = new() { [id] = null };
        ReadStrings(bytes, fields, complete, token, paragraphs: false);
        return fields[id] ?? (complete ? "" : null);
    }

    // A selected map can refer to the same table for its author, description and
    // loading screen. Resolve only the requested IDs, in a single pass.
    private static void ReadStrings(
        byte[] bytes,
        Dictionary<int, string?> fields,
        bool complete,
        CancellationToken token,
        bool paragraphs
    )
    {
        // Decode lines as needed. A prefix can end in the middle of a later UTF-8 character.
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);
        bool target = false,
            inValue = false;
        int id = 0,
            remaining = fields.Count;
        int limit = paragraphs ? MapTextLimit : MaxTitleCharacters;
        StringBuilder value = new();
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            // The prefix may end halfway through a line, even just after a literal '}'.
            if (!complete && reader.Peek() == -1)
                return;
            var trimmed = line.AsSpan().Trim();
            if (inValue)
            {
                if (trimmed.SequenceEqual("}"))
                {
                    if (target)
                    {
                        string text = value.ToString();
                        fields[id] =
                            text.Contains('\uFFFD') ? ""
                            : paragraphs ? text.Trim()
                            : DisplayTitle(text);
                        if (--remaining == 0)
                            return;
                        value.Clear();
                        target = false;
                    }
                    inValue = false;
                }
                else if (target)
                {
                    if (value.Length != 0)
                        value.Append(paragraphs ? '\n' : ' ');
                    if (line.Length > limit - value.Length)
                    {
                        fields[id] = "";
                        if (--remaining == 0)
                            return;
                        value.Clear();
                        target = false;
                        continue;
                    }
                    value.Append(line);
                }
                continue;
            }
            if (trimmed.SequenceEqual("{"))
                inValue = true;
            else if (!trimmed.IsEmpty && !trimmed.StartsWith("//", StringComparison.Ordinal))
                target =
                    trimmed.Length > 7
                    && trimmed.StartsWith("STRING", StringComparison.OrdinalIgnoreCase)
                    && char.IsWhiteSpace(trimmed[6])
                    && int.TryParse(trimmed[7..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id)
                    && fields.TryGetValue(id, out var found)
                    && found == null;
        }
    }
}
