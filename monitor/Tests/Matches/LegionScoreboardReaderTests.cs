using System.Buffers.Binary;
using System.Text;
using Wc3.SimpleApi;

// A synthetic copy of the event-time UI layout with fictional players. The reader
// gets a byte provider, so every request and both consistency checks are observable.
internal static class LegionScoreboardReaderTests
{
    public static void Run(Action<bool, string> check)
    {
        var unsupported = new GameProcess(-1, 0, "fixture", "unsupported");
        check(
            LegionScoreboardReader.Read(unsupported, CancellationToken.None).Count == 0,
            "an unsupported game build returns before opening any process"
        );
        var board = new Fixture();
        var players = board.Read();
        check(
            players.SequenceEqual([
                new LegionScoreboardPlayer("One#1001", "Loss", 1500, 5),
                new LegionScoreboardPlayer("Two", "Win", 1300, -12),
                new LegionScoreboardPlayer("Three", "Draw", 1200, 0),
            ]),
            "stable personal scoreboard outcomes and signed ELOs remain independent"
        );
        check(
            board.RegistryReads == 4 && board.Calls < 300 && board.TotalBytes < 4096,
            "two final snapshots recheck the named frame and stay within the field budget"
        );
        board.Text(0, 1, "별구름");
        board.Text(0, 2, "Север");
        board.Text(0, 3, "( Teal )");
        check(
            board.Read() is [{ Name: "별구름" }, { Name: "Север" }, { Name: "( Teal )" }],
            "the final board retains Unicode names and map-provided color labels"
        );

        board = new(includeDepartures: true);
        check(
            board.Read()
                is [
                    { LeftAtSeconds: 134, Result: "Draw", Change: 5 },
                    { LeftAtSeconds: null },
                    { LeftAtSeconds: null },
                ],
            "the final Left At row binds the game clock to its column and treats Here and End as finishes"
        );
        board.Text(18, 0, "Game Length");
        check(
            board.Read().Count(p => p.LeftAtSeconds != null) == 0,
            "a clock in a different statistic cannot penalize a player"
        );
        board.Text(18, 0, "Left At");
        board.Text(18, 1, "02:99");
        board.Text(18, 2, "");
        check(
            board.Read()
                is [
                    { LeftAtSeconds: null },
                    { LeftAtSeconds: null, DepartureCellPending: true },
                    { LeftAtSeconds: null },
                ],
            "an invalid or empty departure cell preserves the other scoreboard evidence"
        );
        int boardChangeRead = board.RegistryReads + 3;
        board.OnRegistry = reads =>
        {
            if (reads == boardChangeRead)
                board.Text(18, 1, "02:14");
        };
        check(
            board.Read() is LegionScoreboardCapture { Unsettled: true } changing
                && changing.Count == 3
                && changing[0].LeftAtSeconds == null,
            "a changing departure is retried without discarding stable personal results"
        );

        board = new();
        board.Text(1, 0, "Wins");
        check(board.Read().Count == 0 && !board.ReadPlayerText, "rank or ordinary boards do not read player columns");
        board = new();
        board.Text(2, 0, "Winner/Loser");
        check(board.Read().Count == 0, "duplicated outcome label cannot stand in for an ELO row");
        board = new();
        board.Text(2, 0, "Final ELO");
        check(
            board.Read() is LegionScoreboardCapture other
                && other.Count == 3
                && other.All(p => p.Change == null)
                && other.Table.PlayerField("Two", "Final ELO") == "1300 (-12)",
            "unknown labels retain their original cells independently of results"
        );
        board = new();
        board.Text(0, 2, "ONE#1001");
        board.Text(2, 2, "");
        check(
            board.Read().Select(p => p.Name).SequenceEqual(["Three"]),
            "skip both ambiguous columns even when one is incomplete"
        );
        board = new();
        board.Text(2, 3, "1200");
        board.Text(1, 2, "Playing");
        check(
            board.Read()
                is [{ Result: "Loss" }, { Result: "Unresolved", Change: -12 }, { Result: "Draw", Change: null }],
            "a missing change or unknown personal result leaves the independent facts available"
        );
        board = new();
        board.MalformedText(0, 1);
        board.UnterminatedText(1, 2);
        check(
            board.Read() is [{ Name: "Two", Result: "Unresolved" }, { Name: "Three", Result: "Draw" }],
            "malformed names cannot bind a player and invalid outcomes leave other facts intact"
        );
        board = new();
        board.IncompleteCell(2, 1);
        check(
            board.Read() is [{ Result: "Loss", Change: null }, { Change: -12 }, { Change: 0 }],
            "an unavailable ELO cell preserves that player's loss and the other ratings"
        );
        board = new();
        board.OnRegistry = reads =>
        {
            if (reads == 3)
                board.Text(2, 2, "1300 (+5)");
        };
        check(
            board.Read() is LegionScoreboardCapture { Unsettled: true } unstable
                && unstable is [{ Change: 5 }, { Change: null }, { Change: 0 }],
            "only the rating that changed between samples is withheld"
        );
        board = new();
        board.OnRegistry = reads =>
        {
            if (reads == 2)
                board.CorruptPanelType();
        };
        check(board.Read().Count == 0, "panel teardown during a snapshot discards the board");
        board = new();
        board.RowCycle();
        check(
            board.Read().Count == 0 && board.Calls < 30,
            "row cycle is bounded before interpreting any player column"
        );
        board = new();
        board.RegistryCycle();
        check(
            board.Read().Count == 0 && board.Calls < 15,
            "key collision cycle in the frame registry returns no board"
        );
        board = new();
        board.PartialHeader = true;
        check(board.Read().Count == 0 && board.Calls == 1, "partial registry header stops before any pointer lookup");
        board = new();
        using var cancelled = new CancellationTokenSource();
        board.OnRegistry = reads =>
        {
            if (reads == 2)
                cancelled.Cancel();
        };
        bool stopped = false;
        try
        {
            board.Read(cancelled.Token);
        }
        catch (OperationCanceledException)
        {
            stopped = true;
        }
        check(
            stopped && board.ReadsAfterCancellation == 0,
            "phase cancellation stops all later scoreboard reads immediately"
        );
        board = new();
        try
        {
            board.Read(cancelled.Token);
        }
        catch (OperationCanceledException) { }
        check(board.Calls == 0, "inactive phase cannot start a field read");
        CheckFullBoard(check);
        foreach (
            var invalid in new[]
            {
                "1500",
                "1500 (5)",
                "2147483648 (+1)",
                "1 (-2147483649)",
                "1 (+1) wins",
                "1500 (+2.5)",
            }
        )
            check(
                !LegionScoreboardReader.TryParsePlayer("One", "Winner", invalid, out _),
                "invalid displayed ELO rejected: " + invalid
            );
    }

    static void CheckFullBoard(Action<bool, string> check)
    {
        var labels = new[]
        {
            "",
            "Win Streak",
            "Wins",
            "Kills",
            "Gold From Kills",
            "Current Gold",
            "Current Income",
            "Gold From Inc.",
            "Current Lumber",
            "Total Lumber",
            "Fighters Value",
            "Leaks",
            "Leaks Caught",
            "Workers",
            "Summons Sent",
            "Upgrades",
            "Challenges",
            "New Statistic",
            "Left At",
            "Winner/Loser",
            "",
            "Winner's King",
            "Game Length",
            "",
            "",
            "",
        };
        var grid = labels.Select(label => new[] { label }.Concat(Enumerable.Repeat("0", 8)).ToArray()).ToArray();
        for (int col = 1; col <= 8; col++)
        {
            grid[0][col] = "Slot" + (9 - col);
            grid[2][col] = "11 (52%)";
            grid[13][col] = "1/0";
            grid[18][col] = col == 8 ? "00:02:14" : "Here";
            grid[19][col] = "Draw";
        }
        grid[17][8] = "unrecognized value";
        grid[21][1] = "5000 HP (0 Heals)";
        grid[22][1] = "00:47:37 (Level 25)";
        grid[24][3] = "Most Wood";
        grid[24][4] = "Slot1";
        (grid[17], grid[18]) = (grid[18], grid[17]);
        var board = new Fixture(grid: grid);
        board.SetNativeTitle();
        var result = board.Read() as LegionScoreboardCapture;
        check(
            result is { Count: 8 }
                && result[7] is { Name: "Slot1", LeftAtSeconds: 134, Result: "Draw", Change: null }
                && result.Table.PlayerCount("Slot1", "Win Streak") == 0
                && result.Table.Wins("Slot1") == (11, 52)
                && result.Table.Workers("Slot1") == (1, 0)
                && result.Table.PlayerField("Slot1", "New Statistic") == "unrecognized value"
                && result.Table.TeamElo() == (1500, 1600)
                && result.Table.WinningKing() == (5000, 0)
                && result.Table.GameLength() == (TimeSpan.FromSeconds(2857), 25)
                && result.Table.SummaryField("Most Wood") == "Slot1"
                && board.Calls < 2600
                && board.TotalBytes < 40000,
            "full eight-player table retains inserted fields, reordered names, summaries and awards on a streak board"
        );

        board.EmptyRow(20);
        check(
            board.Read() is LegionScoreboardCapture spacer && spacer.Table.SummaryField("Most Wood") == "Slot1",
            "a spacer row with no allocated cells preserves the footer"
        );
        board.EndRowsAt(19);
        check(
            board.Read() is LegionScoreboardCapture { Count: 8, Unsettled: true } partial
                && partial.Table.SummaryField("Most Wood") == null,
            "a cleanly terminated partial table retains stable results while its footer is pending"
        );
        board = new Fixture(grid: grid);
        board.SetNativeTitle(linked: false);
        check(
            board.Read() is LegionScoreboardCapture withoutTitle
                && withoutTitle.Table.Title == ""
                && withoutTitle.Count == 8,
            "an unrelated native title cannot be attached to this table"
        );

        grid[18][0] = "Left At";
        check(
            new Fixture(grid: grid).Read().All(p => p.LeftAtSeconds == null),
            "duplicate departure labels cannot assign a leave"
        );
        grid[19][0] = "Playing";
        board = new Fixture(grid: grid);
        check(board.Read().Count == 0 && !board.ReadPlayerText, "an ordinary full-size table reads only row labels");
    }

    sealed class Fixture
    {
        const ulong Image = 0x140000000,
            Registry = Image + 0x2f288e0,
            Heap = 0x100000;
        const ulong ContextBuckets = Heap,
            Context = Heap + 0x200,
            NameBuckets = Heap + 0x400;
        const ulong Collision = Heap + 0x600,
            Entry = Heap + 0x700,
            KeyText = Heap + 0x800;
        const ulong Panel = Heap + 0x1000,
            Table = Heap + 0x2000;
        readonly byte[] root = new byte[20],
            heap = new byte[0xa0000];
        public Action<int>? OnRegistry;
        public bool ReadPlayerText,
            PartialHeader;
        public int RegistryReads,
            Calls,
            TotalBytes,
            ReadsAfterCancellation;

        static ulong Node(int row) => Heap + 0x3000 + 0x20UL * (ulong)row;

        static ulong Row(int row) => Heap + 0x4000 + 0x100UL * (ulong)row;

        static ulong Cells(int row) => Heap + 0x9000 + 0x400UL * (ulong)row;

        static ulong TextObject(int row, int col) => Heap + 0x20000 + 0x40UL * (ulong)(9 * row + col);

        static ulong Content(int row, int col) => Heap + 0x40000 + 0x80UL * (ulong)(9 * row + col);

        Span<byte> At(ulong address, int length) => heap.AsSpan(checked((int)(address - Heap)), length);

        void U64(ulong address, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(At(address, 8), value);

        void U32(ulong address, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(At(address, 4), value);

        public Fixture(bool includeDepartures = false, string[][]? grid = null)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(root, ContextBuckets);
            U64(ContextBuckets + 16, Context);
            U64(Context + 0x60, NameBuckets);
            U32(Context + 0x70, 7);
            U64(NameBuckets + 24 * 4 + 16, Collision);
            U32(Collision, 3);
            U64(Collision + 8, Entry);
            U32(Entry, 0x0682c99c);
            U64(Entry + 0x28, KeyText);
            "Multiboard\0"u8.CopyTo(At(KeyText, 11));
            U64(Entry + 0x30, Panel);
            U64(Panel, Image + 0x27f1e40);
            U64(Panel + 0x300, Table);
            U32(Panel + 0x30c, (uint)(grid?[0].Length ?? 4));
            U64(Table + 0x4d0, Node(0));
            string[][] rows =
            [
                ["Players", "|cffff0000One#1001|r", "Two", "Three"],
                ["Winner/Loser", "Loser", "Winner", "Draw"],
                ["ELO", "1500 (+5)", "1300 (-12)", "1200 (+0)"],
                ["Wins", "1", "3", "0"],
            ];
            if (includeDepartures)
            {
                rows[1] = ["Winner/Loser", "Draw", "Draw", "Draw"];
                rows =
                [
                    .. rows,
                    .. Enumerable.Repeat(new[] { "Stat", "", "", "" }, 14),
                    ["|cff9FC8F8Left At|r", "|cff99999900:02:14|r", "Here", "|cff999999End|r"],
                ];
            }
            rows = grid ?? rows;
            U32(Panel + 0x308, (uint)rows.Length);
            for (int r = 0; r < rows.Length; r++)
            {
                U64(Node(r) + 8, r + 1 < rows.Length ? Node(r + 1) : 1);
                U64(Node(r) + 16, Row(r));
                U64(Row(r), Image + 0x27f1788);
                U64(Row(r) + 0x90, Cells(r));
                U64(Row(r) + 0x98, (ulong)rows[r].Length);
                for (int c = 0; c < rows[r].Length; c++)
                {
                    U64(Cells(r) + (ulong)c * 72 + 0x10, TextObject(r, c));
                    U64(TextObject(r, c) + 0x38, Content(r, c));
                    Text(r, c, rows[r][c]);
                }
            }
        }

        public void SetNativeTitle(bool linked = true)
        {
            ulong owner = Heap + 0x11000,
                text = Heap + 0x11400,
                content = Heap + 0x11500;
            U64(Panel + 0x290, owner);
            U64(owner, Image + 0x27c0a88);
            U64(owner + 0x58, linked ? Panel : 0);
            U64(owner + 0xd0, text);
            U64(text + 0x38, content);
            "Board    ELO: (|c00ff02021500|r vs |c00fffc001600|r)\0"u8.CopyTo(At(content, 128));
        }

        public void Text(int row, int col, string value)
        {
            var dest = At(Content(row, col), 128);
            dest.Clear();
            Encoding.UTF8.GetBytes(value, dest);
        }

        public void MalformedText(int row, int col)
        {
            var dest = At(Content(row, col), 128);
            dest.Clear();
            dest[0] = 0xff;
        }

        public void UnterminatedText(int row, int col) => At(Content(row, col), 128).Fill((byte)'x');

        public void IncompleteCell(int row, int col) => U64(Cells(row) + (ulong)col * 72 + 0x10, 3);

        public void CorruptPanelType() => U64(Panel, Image + 0x1234);

        public void EmptyRow(int row) => U64(Row(row) + 0x98, 0);

        public void EndRowsAt(int row) => U64(Node(row) + 8, 1);

        public void RowCycle() => U64(Node(0) + 8, Node(0));

        public void RegistryCycle() => U64(Collision + 8, Collision);

        byte[] ReadField(ulong address, int length, ulong allocation, CancellationToken token)
        {
            Calls++;
            TotalBytes += length;
            if (token.IsCancellationRequested)
                ReadsAfterCancellation++;
            if (address == Registry)
            {
                if (allocation != Image || length != 20)
                    throw new Exception("Unpinned registry read");
                RegistryReads++;
                OnRegistry?.Invoke(RegistryReads);
                return PartialHeader ? root[..8] : root.ToArray();
            }
            if (allocation != 0 || address < Heap || address + (ulong)length > Heap + (ulong)heap.Length)
                throw new Exception("Read outside the synthetic scoreboard");
            if (address >= Content(0, 0) && (address - Content(0, 0)) / 128 % 9 != 0)
                ReadPlayerText = true;
            return At(address, length).ToArray();
        }

        public IReadOnlyList<LegionScoreboardPlayer> Read(CancellationToken token = default) =>
            LegionScoreboardReader.ReadStable(new("fixture", Image, Warcraft24371Layouts.Instance), ReadField, token);
    }
}
