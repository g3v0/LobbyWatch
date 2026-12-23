using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Wc3.SimpleApi;

public sealed record LegionScoreboardPlayer(string Name, string Result, int? DisplayedElo, int? Change)
{
    public int? LeftAtSeconds { get; init; }
    public bool DepartureCellPending { get; init; }
}

public sealed class LegionScoreboardCapture(
    IList<LegionScoreboardPlayer> players,
    LegionBoardTable table,
    bool unsettled
) : System.Collections.ObjectModel.ReadOnlyCollection<LegionScoreboardPlayer>(players)
{
    public LegionBoardTable Table { get; } = table;
    public bool Unsettled { get; } = unsettled;
}

/// <summary>Reads the displayed Legion final multiboard on the verified Warcraft build.
/// The caller must cancel when its active match ends. An unavailable or unsettled board yields no rows.</summary>
public static class LegionScoreboardReader
{
    public static IReadOnlyList<LegionScoreboardPlayer> Read(GameProcess game, CancellationToken token) =>
        Read(game, token, out _);

    public static IReadOnlyList<LegionScoreboardPlayer> Read(
        GameProcess game,
        CancellationToken token,
        out ObservationFailureReason failure
    )
    {
        token.ThrowIfCancellationRequested();
        var resolution = NativeBuildProfile.Resolve(game, token);
        failure = resolution.FailureReason;
        var profile = resolution.Profile;
        if (profile == null)
            return [];
        try
        {
            token.ThrowIfCancellationRequested();
            using var memory = new ReadOnlyMemory(game);
            var players = ReadStable(profile, memory.ReadDataField, token, out bool failed);
            if (failed)
                failure = ObservationFailureReason.NativeStateUnavailable;
            token.ThrowIfCancellationRequested();
            if (players.Count > 0)
                NativeBuildProfile.ValidateProcess(game);
            token.ThrowIfCancellationRequested();
            return players;
        }
        catch (Exception error) when (NativeProfileResolution.IsExpectedFailure(error))
        {
            token.ThrowIfCancellationRequested();
            failure = ObservationFailureReason.NativeStateUnavailable;
            return [];
        }
    }

    internal static IReadOnlyList<LegionScoreboardPlayer> ReadStable(
        NativeBuildProfile profile,
        Func<ulong, int, ulong, CancellationToken, byte[]> read,
        CancellationToken token
    ) => ReadStable(profile, read, token, out _);

    static IReadOnlyList<LegionScoreboardPlayer> ReadStable(
        NativeBuildProfile profile,
        Func<ulong, int, ulong, CancellationToken, byte[]> read,
        CancellationToken token,
        out bool failed
    )
    {
        failed = false;
        try
        {
            var first = new BoardSample(profile, read, token).Read();
            if (first is null)
                return [];
            var second = new BoardSample(profile, read, token).Read();
            token.ThrowIfCancellationRequested();
            if (
                second is null
                || first.Layout != second.Layout
                || !first.Cells[0].SequenceEqual(second.Cells[0])
                || !first.Cells.Select(row => row[0]).SequenceEqual(second.Cells.Select(row => row[0]))
            )
                return [];
            bool unsettled = first.Incomplete || second.Incomplete || first.Title != second.Title;
            for (int r = 1; r < second.Cells.Length; r++)
            for (int c = 1; c < second.Cells[r].Length; c++)
                if (first.Cells[r][c] != second.Cells[r][c])
                {
                    second.Cells[r][c] = "";
                    unsettled = true;
                }
            var table = new LegionBoardTable(second.Cells, first.Title == second.Title ? second.Title : "");
            return ParseTable(table, unsettled);
        }
        catch (InvalidDataException)
        {
            failed = true;
            token.ThrowIfCancellationRequested();
            return [];
        }
    }

    /// <summary>Interpret stable cells, including tables retained by earlier versions.</summary>
    public static IReadOnlyList<LegionScoreboardPlayer> ParseTable(LegionBoardTable table, bool unsettled = false)
    {
        int results = table.FieldRow("Winner/Loser"),
            elo = table.FieldRow("ELO"),
            left = table.FieldRow("Left At");
        if (results <= 0 || !table.Cells[results].Skip(1).Any(value => Outcome(value) != null))
            return [];
        var players = new List<LegionScoreboardPlayer>();
        for (int c = 1; c < table.Cells[0].Count; c++)
        {
            string name = table.Cells[0][c],
                result = table.Cells[results][c];
            if (name.Length is 0 or > 64 || LegionBoardTable.UniqueIndex(table.Cells[0], name) != c)
                continue;
            string personal = Outcome(result) ?? "Unresolved";
            string rating = elo < 0 ? "" : table.Cells[elo][c];
            var pair = ParseRating(rating);
            string departure = left < 0 ? "" : table.Cells[left][c];
            bool timed = LegionBoardTable.TryClock(departure, out var time);
            if (personal == "Unresolved" && !timed && !pair.HasValue)
                continue;
            if (elo >= 0 && rating.Length == 0)
                unsettled = true;
            players.Add(
                new(name, personal, pair?.Displayed, pair?.Change)
                {
                    LeftAtSeconds = timed ? (int)time.TotalSeconds : null,
                    DepartureCellPending = left >= 0 && departure.Length == 0,
                }
            );
        }
        return players.Count == 0 ? [] : new LegionScoreboardCapture(players, table, unsettled);
    }

    static string? Outcome(string value) =>
        value.Trim().ToUpperInvariant() switch
        {
            "WINNER" or "WIN" or "VICTORY" => "Win",
            "LOSER" or "LOSS" or "DEFEAT" => "Loss",
            "DRAW" => "Draw",
            _ => null,
        };

    public static bool TryParsePlayer(
        string name,
        string result,
        string displayedElo,
        out LegionScoreboardPlayer? player
    )
    {
        player = null;
        if (
            name is not { Length: > 0 and <= 128 }
            || result is not { Length: > 0 and <= 128 }
            || displayedElo is not { Length: > 0 and <= 128 }
        )
            return false;
        name = WarcraftText.Plain(name).Trim();
        var outcome = Outcome(WarcraftText.Plain(result));
        if (name.Length is 0 or > 64 || name.Any(char.IsControl) || outcome == null)
            return false;
        if (ParseRating(WarcraftText.Plain(displayedElo)) is not { } pair)
            return false;
        player = new(name, outcome, pair.Displayed, pair.Change);
        return true;
    }

    static (int Displayed, int Change)? ParseRating(string value)
    {
        var rating = value.AsSpan().Trim();
        int opening = rating.IndexOf('(');
        if (opening <= 0 || rating[^1] != ')')
            return null;
        var before = rating[..opening].TrimEnd();
        var delta = rating[(opening + 1)..^1];
        if (
            before.IsEmpty
            || before.IndexOfAnyExceptInRange('0', '9') >= 0
            || delta.Length < 2
            || delta[0] is not ('+' or '-')
            || delta[1..].IndexOfAnyExceptInRange('0', '9') >= 0
            || !int.TryParse(before, NumberStyles.None, CultureInfo.InvariantCulture, out int start)
            || !int.TryParse(delta, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int change)
        )
            return null;
        return (start, change);
    }

    readonly record struct Layout(ulong Board, ulong Table, ulong FirstRow, uint Rows, uint Columns);

    readonly record struct Row(ulong Cells, int Count);

    sealed record Sample(Layout Layout, string[][] Cells, string Title, bool Incomplete);

    sealed class BoardSample(
        NativeBuildProfile profile,
        Func<ulong, int, ulong, CancellationToken, byte[]> read,
        CancellationToken token
    )
    {
        readonly LegionScoreboardLayout fields = profile.Layouts.Scoreboard;
        static readonly UTF8Encoding StrictUtf8 = new(false, true);
        readonly long started = Stopwatch.GetTimestamp();
        int calls,
            bytes;

        byte[] Field(ulong address, int length, ulong allocation = 0)
        {
            token.ThrowIfCancellationRequested();
            bytes += length;
            if (
                ++calls > 8192
                || bytes > 131072
                || Stopwatch.GetElapsedTime(started).TotalMilliseconds > 500
                || !NativeBuildProfile.IsUserPointer(address, length)
            )
                throw new InvalidDataException();
            byte[] result = read(address, length, allocation, token);
            token.ThrowIfCancellationRequested();
            if (result.Length != length)
                throw new InvalidDataException();
            return result;
        }

        static ulong Object(ulong address) =>
            NativeBuildProfile.IsUserPointer(address) && (address & 7) == 0
                ? address
                : throw new InvalidDataException();

        static ulong U64(byte[] data, int offset = 0) => BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));

        static uint U32(byte[] data, int offset = 0) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));

        ulong Pointer(ulong address) => U64(Field(address, 8));

        // Lookup in the two verified buckets only: creation context zero, then its named frame.
        ulong Find(byte[] header, uint key, bool named)
        {
            ulong buckets = Object(U64(header));
            uint mask = U32(header, fields.RegistryMask);
            if (mask >= 65536 || (mask & (mask + 1)) != 0)
                throw new InvalidDataException();
            var bucket = Field(buckets + (ulong)fields.BucketSize * (key & mask), fields.BucketSize);
            int link = BinaryPrimitives.ReadInt32LittleEndian(bucket);
            if (link is < -128 or > 128 || (link & 7) != 0)
                throw new InvalidDataException();
            ulong node = U64(bucket, fields.BucketHead);
            var seen = new HashSet<ulong>();
            for (int i = 0; i < 12 && seen.Add(node); i++)
            {
                Object(node);
                if (
                    U32(Field(node, 4)) == key
                    && (!named || Field(Pointer(node + fields.FrameName), 11).AsSpan().SequenceEqual("Multiboard\0"u8))
                )
                    return node;
                node = Pointer((ulong)((long)node + link + fields.LinkBias));
            }
            throw new InvalidDataException();
        }

        Layout CurrentLayout()
        {
            if (!profile.ContainsRva(fields.RegistryRva, fields.RegistrySize))
                throw new InvalidDataException();
            var registry = Field(profile.ModuleBase + fields.RegistryRva, fields.RegistrySize, profile.ModuleBase);
            ulong context = Find(registry, 0, false);
            ulong entry = Find(Field(context + fields.ContextFrames, fields.RegistrySize), fields.BoardNameKey, true);
            ulong board = Object(Pointer(entry + fields.FrameBoard));
            if (Pointer(board) != profile.ModuleBase + fields.BoardVTableRva)
                throw new InvalidDataException();
            var layout = Field(board + fields.BoardTable, fields.TableHeaderSize);
            ulong table = Object(U64(layout));
            uint rows = U32(layout, fields.RowCount),
                columns = U32(layout, fields.ColumnCount);
            if (rows is < 3 or > 64 || columns is < 2 or > 24)
                throw new InvalidDataException();
            return new(board, table, Object(Pointer(table + fields.FirstRow)), rows, columns);
        }

        string Cell(Row row, int column) =>
            column >= row.Count ? "" : Text(row.Cells + (ulong)column * fields.CellStride, 128);

        string Title(Layout layout)
        {
            try
            {
                ulong owner = Object(Pointer(layout.Board + fields.TitleOwner));
                if (
                    Pointer(owner) != profile.ModuleBase + fields.TitleVTableRva
                    || Pointer(owner + fields.TitleBoard) != layout.Board
                )
                    return "";
                return Text(owner + fields.TitleWrapper, 512);
            }
            catch (InvalidDataException)
            {
                return "";
            }
        }

        string Text(ulong wrapper, int limit)
        {
            try
            {
                ulong obj = Pointer(wrapper + fields.TextObject);
                if (obj == 0)
                    return "";
                ulong text = Pointer(Object(obj) + fields.TextBytes);
                if (!NativeBuildProfile.IsUserPointer(text, limit))
                    return "";
                Span<byte> raw = stackalloc byte[limit];
                for (int offset = 0; offset < raw.Length; offset += 16)
                {
                    var block = Field(text + (ulong)offset, 16);
                    block.CopyTo(raw[offset..]);
                    int end = Array.IndexOf(block, (byte)0);
                    if (end < 0)
                        continue;
                    var value = StrictUtf8.GetString(raw[..(offset + end)]);
                    return value.Any(char.IsControl) ? "" : WarcraftText.Plain(value).Trim();
                }
            }
            // Individual cells can still be under construction. Structural
            // checks and the second snapshot are required for all accepted columns.
            catch (InvalidDataException) { }
            catch (DecoderFallbackException) { }
            return "";
        }

        public Sample? Read()
        {
            Layout layout = CurrentLayout();
            var seen = new HashSet<ulong>();
            ulong node = layout.FirstRow;
            bool incomplete = false;
            Row NextRow()
            {
                if (!seen.Add(Object(node)))
                    throw new InvalidDataException();
                var link = Field(node + fields.RowLink, fields.RowLinkSize);
                ulong row = Object(U64(link, fields.RowObject));
                if (Pointer(row) != profile.ModuleBase + fields.RowVTableRva)
                    throw new InvalidDataException();
                var data = Field(row + fields.RowCells, fields.CellArraySize);
                ulong count = U64(data, fields.CellCount);
                if (count > 24)
                    throw new InvalidDataException();
                node = U64(link);
                return count == 0 ? default : new Row(Object(U64(data)), (int)Math.Min(count, layout.Columns));
            }
            var rows = new Row[layout.Rows];
            var values = new string[layout.Rows][];
            for (int r = 0; r < rows.Length; r++)
            {
                if (node == 0 || (node & 1) != 0)
                    incomplete = true;
                else
                    rows[r] = NextRow();
                values[r] = new string[layout.Columns];
                values[r][0] = Cell(rows[r], 0);
            }
            // An ordinary in-game board has no personal result row. Read only its labels.
            if (LegionBoardTable.UniqueIndex(values.Select(row => LegionBoardTable.Label(row[0])), "Winner/Loser") < 1)
                return null;
            for (int r = 0; r < rows.Length; r++)
            for (int c = 1; c < values[r].Length; c++)
                values[r][c] = Cell(rows[r], c);
            var title = Title(layout);
            return CurrentLayout() == layout ? new(layout, values, title, incomplete) : null;
        }
    }
}
