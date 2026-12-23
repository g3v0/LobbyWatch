using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LobbyWatch;
using LobbyWatch.Replays;

static partial class ReplayTests
{
    static partial void CheckResearchCandidates(
        ReplayInspection original,
        LegionTdReplayRatingAdapter adapter,
        Action<bool, string> Check
    );

    static byte[] Data(byte[] blocks, bool modern = false, byte[]? slots = null)
    {
        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write(new byte[5]);
        w.Write((byte)1);
        w.Write(Encoding.UTF8.GetBytes("Fixture#1234\0"));
        w.Write((byte)0);
        w.Write(Encoding.UTF8.GetBytes("Game\0\0\0"));
        w.Write(new byte[12]);
        if (modern)
        {
            w.Write((byte)0x38);
            w.Write((byte)3);
            w.Write(0);
        }
        w.Write((byte)0x19);
        slots ??= [];
        w.Write((ushort)(7 + slots.Length));
        w.Write((byte)(slots.Length / 9));
        w.Write(slots);
        w.Write(new byte[6]);
        w.Write(blocks);
        return output.ToArray();
    }

    static byte[] Commands(byte[] command)
    {
        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((byte)0x1f);
        w.Write((ushort)(command.Length + 5));
        w.Write((ushort)100);
        w.Write((byte)1);
        w.Write((ushort)command.Length);
        w.Write(command);
        return output.ToArray();
    }

    static byte[] FileBytes(byte[] data, int blockOutputSize = 8192)
    {
        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write("Warcraft III recorded game\u001a\0"u8);
        w.Write(68);
        w.Write(0); // File size is filled in after all compressed blocks.
        w.Write(1);
        w.Write(data.Length);
        w.Write((data.Length + 8191) / 8192);
        w.Write("PX3W"u8);
        w.Write(10200);
        w.Write((ushort)7003);
        w.Write((ushort)0);
        w.Write(1000);
        w.Write(0);
        for (int offset = 0; offset < data.Length; offset += 8192)
        {
            byte[] padded = new byte[blockOutputSize];
            data.AsSpan(offset, Math.Min(8192, data.Length - offset)).CopyTo(padded);
            using var compressed = new MemoryStream();
            using (var z = new ZLibStream(compressed, CompressionLevel.Fastest, true))
                z.Write(padded);
            w.Write((int)compressed.Length);
            w.Write(8192);
            w.Write(0);
            compressed.WriteTo(output);
        }
        output.Position = 32;
        w.Write((int)output.Length);
        return output.ToArray();
    }

    static byte[] ChatFrame(int size)
    {
        byte[] frame = new byte[size];
        frame[0] = 0x20;
        frame[1] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), checked((ushort)(size - 4)));
        new Random(141).NextBytes(frame.AsSpan(4));
        return frame;
    }

    static void CheckCompressedBlocks(Action<bool, string> check, Action<Action, string> reject)
    {
        int headerLength = Data([]).Length;
        foreach (int size in new[] { 8191, 8192, 8193, 16384 })
        {
            var payload = Data(ChatFrame(size - headerLength));
            var replay = ReplayInspector.Inspect(FileBytes(payload));
            check(
                replay.ChatRecords == 1 && replay.ContentSha256 == Convert.ToHexStringLower(SHA256.HashData(payload)),
                "Replay frames and content hash cover exactly " + size + " payload bytes"
            );
        }
        var small = Data([]);
        var badPadding = FileBytes([.. small, 1]);
        BinaryPrimitives.WriteInt32LittleEndian(badPadding.AsSpan(40), small.Length);
        reject(() => ReplayInspector.Inspect(badPadding), "Nonzero final block padding was accepted");
        foreach (int physicalSize in new[] { 8191, 8193 })
            reject(
                () => ReplayInspector.Inspect(FileBytes(small, physicalSize)),
                "Wrong decompressed block size was accepted"
            );
        var missingBlocks = FileBytes(small);
        BinaryPrimitives.WriteInt32LittleEndian(missingBlocks.AsSpan(40), ReplayInspector.MaxInflatedBytes);
        BinaryPrimitives.WriteInt32LittleEndian(missingBlocks.AsSpan(44), ReplayInspector.MaxInflatedBytes / 8192);
        long before = GC.GetAllocatedBytesForCurrentThread();
        reject(() => ReplayInspector.Inspect(missingBlocks), "Missing compressed blocks were accepted");
        check(
            GC.GetAllocatedBytesForCurrentThread() - before < 1024 * 1024,
            "A one-block file claiming 32 MiB is rejected before allocating its declared payload"
        );

        var chat = ChatFrame(32768);
        byte[] frames = new byte[32 * chat.Length];
        for (int offset = 0; offset < frames.Length; offset += chat.Length)
            chat.CopyTo(frames, offset);
        var large = FileBytes(Data(frames));
        before = GC.GetAllocatedBytesForCurrentThread();
        var parsed = ReplayInspector.Inspect(large);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine(
            $"Replay block fixture: {large.Length} file bytes, {frames.Length + headerLength} payload bytes, {allocated} managed bytes allocated."
        );
        check(
            parsed.ChatRecords == 32 && allocated < 2L * frames.Length,
            "Inspecting the multiblock replay allocated a second payload's worth of managed memory"
        );
    }

    static void CheckActiveRecording(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("ward-recording-");
        try
        {
            var folder = root.CreateSubdirectory("BattleNet/fixture/Replays");
            string name = Path.Combine(folder.FullName, "TempReplay.w3g");
            byte[] fixture = File.ReadAllBytes(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthetic-match.w3g")
            );
            var complete = ReplayInspector.Inspect(fixture);
            var game = new Wc3.SimpleApi.GameProcess(42, DateTime.UtcNow.Ticks, "fixture", "fixture");
            bool held = false;
            var reader = new ActiveRecordingReader(root.FullName, (_, g) => held && g == game);
            using var writer = new FileStream(
                name,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete
            );
            writer.Write(fixture);
            writer.Flush();
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            var holder = game with { Pid = self.Id, StartedTicks = self.StartTime.ToUniversalTime().Ticks };
            check(
                ActiveRecordingReader.UsedBy(name, holder)
                    && !ActiveRecordingReader.UsedBy(name, holder with { StartedTicks = holder.StartedTicks + 1 }),
                "Windows identifies the fixture writer by both PID and creation time"
            );
            check(
                reader.Poll(game) == null && reader.Poll(game) == null,
                "a static temporary replay is never attached"
            );
            writer.WriteByte(1);
            writer.Flush();
            check(
                reader.Poll(game) == null,
                "growth from a file the observed process does not hold cannot create a match"
            );
            held = true;
            writer.WriteByte(2);
            writer.Flush();
            var read = reader.Poll(game);
            check(
                read != null
                    && read.Setup.Map.Sha1 == complete.AdvertisedMapDigest
                    && read.Setup.LobbyName == complete.GameName
                    && read.Setup.Players.Single().Identity == complete.Players.Single().Identity
                    && read.Setup.Key.Length == 64,
                "a growing writer stays open while the setup reader extracts the same map and account as completed import"
            );
            check(
                read!.Setup.Players.Single().ColorIndex == complete.Slots.Single(s => s.Occupied && !s.Computer).Color,
                "mid-game recovery retains the assigned replay color"
            );
            Array.Clear(fixture, 0, 68);
            check(
                ReplayInspector.ReadRecordingSetup(new MemoryStream(fixture))?.Key == read!.Setup.Key,
                "the recording identity is independent of the unfinished envelope"
            );
            fixture[0] = 42;
            check(
                ReplayInspector.ReadRecordingSetup(new MemoryStream(fixture)) == null,
                "an unknown nonempty recording envelope is rejected"
            );
        }
        finally
        {
            root.Delete(true);
        }
    }

    static void DrawDepartures(Action<bool, string> check)
    {
        var fixture = ReplayInspector.Read(Path.Combine(AppContext.BaseDirectory, "Fixtures", "synthetic-match.w3g"));
        Wc3.SimpleApi.BattleTag.TryParse("Birch#1234", out var birch);
        Wc3.SimpleApi.BattleTag.TryParse("Cedar#1234", out var cedar);
        Wc3.SimpleApi.BattleTag.TryParse("Maple#1234", out var maple);
        ReplaySlot[] sides =
        [
            new(1, 0, 0, true, false),
            new(2, 0, 1, true, false),
            new(3, 1, 4, true, false),
            new(4, 1, 5, true, false),
        ];
        ReplayLeave[] leaves =
        [
            new(1, 1, 13, 0, 136000),
            new(2, 1, 13, 0, 162000),
            new(3, 1, 13, 0, 162100),
            new(4, 12, 7, 0, 168000),
        ];
        var replay = fixture with
        {
            DurationMilliseconds = 168000,
            Slots = sides,
            Leaves = leaves,
            Players = [fixture.Players[0], new(2, birch!), new(3, cedar!), new(4, maple!)],
        };
        var ending = new LegionReplayEnding([]);
        ending.Command(141000, 3, "-draw");
        ending.Command(158000, 4, "-draw");
        ending.Command(162000, 2, "-draw");
        var importer = new ReplayMatchImporter();
        RecordedMatch Import(ReplayInspection data) => importer.Prepare(data, "draw.w3g", DateTimeOffset.UtcNow);
        var sparse = Import(
            replay with
            {
                Slots =
                [
                    sides[0],
                    new(0, 0, 2, false, false) { Open = true },
                    sides[1],
                    new(0, 0, 3, false, false),
                    sides[2],
                    sides[3],
                    new(0, 1, 6, true, true),
                ],
            }
        );
        check(
            sparse.OpenSlots is [{ Slot: 1, Team: 0, ColorIndex: 2 }]
                && sparse.Players.Count == 4
                && sparse.Players.Single(p => p.PlayerId == 2).Slot == 2
                && sparse.TeamsReliable,
            "import keeps the gap in slot order independently of player color and team evidence"
        );
        var votesOnly = Import(replay with { LegionEnding = ending.Resolve(168000, sides, leaves) });
        check(
            votesOnly.ExplicitDraw && votesOnly.Players.All(p => !p.LeftEarly),
            "a draw inferred from votes alone cannot time a departure in the final minute"
        );
        ending.Resume(162100, 17, 1);
        ending.Resume(163200, 17, 2);
        var corroborated = replay with { LegionEnding = ending.Resolve(168000, sides, leaves) };
        var draw = Import(corroborated);
        check(
            draw.ExplicitDraw && draw.Players.Where(p => p.LeftEarly).Select(p => p.PlayerId).SequenceEqual([1]),
            "a short draw records the departure before the deciding vote and excludes exits at or after it"
        );
        var native = replay with { Leaves = [.. leaves[..3], leaves[3] with { Result = 10 }] };
        check(
            Import(native).Players.All(p => !p.LeftEarly),
            "native draw status on an exit cannot date the actual draw decision"
        );
        check(
            Import(native with { LegionEnding = corroborated.LegionEnding }).Players.Count(p => p.LeftEarly) == 1,
            "a later native draw preserves the independent timing from the Legion ending"
        );
        var old = draw with
        {
            ReplayEvidenceVersion = 6,
            Players = draw.Players.Select(p => p with { LeftEarly = false }).ToArray(),
        };
        check(
            ReplayMatchImporter.NeedsEvidenceReread(old) && !ReplayMatchImporter.NeedsEvidenceReread(draw),
            "a previously imported draw with a possible missed departure is selected for one reread"
        );
        var together = old with
        {
            Players = old.Players.Select(p => p with { LeftAtMilliseconds = old.DurationMilliseconds }).ToArray(),
        };
        check(
            !ReplayMatchImporter.NeedsEvidenceReread(together)
                && !ReplayMatchImporter.NeedsEvidenceReread(old with { ExplicitDraw = false }),
            "the departure upgrade passes over unrelated version-six games and simultaneous closing exits"
        );
    }

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok)
                throw new Exception(why);
            checks++;
        }
        void Reject(Action action, string why)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            {
                checks++;
                return;
            }
            throw new Exception(why);
        }
        CheckActiveRecording(Check);
        Check(
            ReplayInspector.IsSavedReplayName("Saved.W3G")
                && ReplayInspector.IsSavedReplayName(@"C:\Fixture\MyTempReplay.w3g")
                && !ReplayInspector.IsSavedReplayName(@"C:\Fixture\tEMPrEPLAY.W3G")
                && !ReplayInspector.IsSavedReplayName("")
                && !ReplayInspector.IsSavedReplayName("Saved.w3g.tmp"),
            "saved replay names accept a filename or path, exclude the active recording and require the replay extension"
        );
        byte[] sync = [(byte)0x78, .. Encoding.UTF8.GetBytes("rating\0Fixture:1500\0"), 0, 0, 0, 0];
        var framed = Data(Commands(sync));
        var file = FileBytes(framed);
        Check(ReplayInspector.Inspect(file).Syncs.Count == 0, "ordinary inspection retains no sync payloads");
        ReplayInspection InspectRecovery(byte[] data) => ReplayInspector.Inspect(data, default, recovery: true);
        var original = InspectRecovery(file);
        var seats = ReplayInspector.Inspect(
            FileBytes(
                Data(
                    Commands(sync),
                    slots:
                    [
                        0,
                        0,
                        0,
                        0,
                        1,
                        4,
                        0,
                        0,
                        0,
                        0,
                        0,
                        1,
                        0,
                        1,
                        5,
                        0,
                        0,
                        0,
                        0,
                        0,
                        2,
                        1,
                        1,
                        6,
                        0,
                        0,
                        0,
                        0,
                        0,
                        0,
                        0,
                        24,
                        7,
                        0,
                        0,
                        0,
                    ]
                )
            )
        );
        Check(
            ReplaySlot.OpenSeats(seats.Slots) is [{ Slot: 0, Team: 1, ColorIndex: 4 }],
            "the replay slot table distinguishes open seats from closed, computer and observer slots"
        );
        CheckCompressedBlocks(Check, Reject);
        DrawDepartures(Check);
        Check(original.Syncs is [{ Prefix: "rating", PlayerId: 1, Milliseconds: 100 }], "sync sender and time");
        Check(
            original.Sha256.Length == 64 && original.Timeslots == 1 && original.Commands == 1 && original.FrameComplete,
            "identity and frame counts"
        );
        Check(
            original.DurationMilliseconds == 100 && original.ContentSha256.Length == 64 && original.GameName == "Game",
            "duration and normalized replay identity retained"
        );
        var differentlyWrapped = (byte[])file.Clone();
        differentlyWrapped[64] ^= 1;
        var wrapped = ReplayInspector.Inspect(differentlyWrapped);
        Check(
            wrapped.ContentSha256 == original.ContentSha256 && wrapped.Sha256 != original.Sha256,
            "wrapper changes do not create a new content identity"
        );
        byte[] leave = [0x17, 12, 0, 0, 0, 1, 9, 0, 0, 0, 255, 255, 255, 255];
        var ending = ReplayInspector.Inspect(FileBytes(Data([.. Commands(sync), .. leave])));
        Check(
            ending.Leaves is [{ PlayerId: 1, Reason: 12, Result: 9, Counter: uint.MaxValue, Milliseconds: 100 }],
            "leave evidence retains unsigned raw values and replay time"
        );
        var adapter = new LegionTdReplayRatingAdapter();
        Check(
            adapter
                .Read(new(original, null, new Dictionary<int, Wc3.SimpleApi.BattleTag>(), DateTimeOffset.UtcNow))
                .Observations.Count == 0,
            "rating text cannot invent ELO"
        );
        byte[] chat = [0x20, 1, (byte)(sync.Length + 1), 0, 0x10, .. sync];
        var result = InspectRecovery(FileBytes(Data(chat)));
        Check(result.ChatRecords == 1 && result.Syncs.Count == 0, "chat never searched for syncs");
        result = InspectRecovery(FileBytes(Data(Commands([0xff, .. sync]))));
        Check(result.UnknownActions.Count == 1 && result.Syncs.Count == 0, "unknown action stops command");
        result = InspectRecovery(FileBytes(Data([.. Commands([0xff, .. sync]), .. Commands(sync)])));
        Check(result.UnknownActions.Count == 1 && result.Syncs.Count == 1, "next command independently framed");
        result = InspectRecovery(
            FileBytes(Data(Commands([0x77, 0, 0, 0, 0, 0, 0, 0, 0, (byte)sync.Length, 0, 0, 0, .. sync])))
        );
        Check(result.Syncs.Count == 0, "opaque old payload not sync strings");
        result = InspectRecovery(FileBytes(Data(Commands([0x77, .. sync[1..]]), true)));
        Check(result.Post202 && result.Syncs.Count == 1, "pinned modern dialect uses raw 0x77 string sync");
        foreach (bool modern in new[] { false, true })
        {
            byte[] message = [(byte)(modern ? 0x77 : 0x78), .. sync[1..]];
            var paused = InspectRecovery(
                FileBytes(Data([.. Commands([0x01]), .. Commands([0x02]), .. Commands(message), .. leave], modern))
            );
            Check(
                paused.FrameComplete
                    && paused.Commands == 3
                    && paused.Syncs.Count == 1
                    && paused.Leaves.Count == 1
                    && paused.UnknownActions.Count == 0,
                "Standalone pause and resume preserve subsequent syncs and ending records"
            );
            var combined = InspectRecovery(FileBytes(Data(Commands([0x01, 0x02, .. message]), modern)));
            Check(
                combined.Syncs.Count == 1 && combined.UnknownActions.Count == 0,
                "Pause cannot consume the following action in the same command"
            );
            Reject(
                () => ReplayInspector.Inspect(FileBytes(Data(Commands([0x01, 0x03]), modern))),
                "Pause fix does not relax truncated game-speed payloads"
            );
        }
        var unsupported = FileBytes(Data(Commands([0x77, .. sync[1..]]), true));
        unsupported[56] = 1;
        Reject(() => ReplayInspector.Inspect(unsupported), "unknown modern build does not reuse action profile");
        byte[] player = [8, 1, 18, 12, .. Encoding.UTF8.GetBytes("Fixture#1234"), 57, 0, 0, 0, 0, 0, 0, 0, 0];
        foreach (var name in new[] { "별구름#1234", "Север#3456", "𠮷川#9012" })
        {
            var utf8 = Encoding.UTF8.GetBytes(name);
            byte[] field = [8, 2, 18, (byte)utf8.Length, .. utf8];
            Check(
                ReplayPlayerMetadata.Parse([10, (byte)field.Length, .. field]) is [{ Identity.Display: var found }]
                    && found == name,
                "replay metadata accepts full UTF-8 account names without changing their spelling"
            );
        }
        byte[] metadata = [10, (byte)player.Length, .. player];
        var names = ReplayPlayerMetadata.Parse(metadata);
        CheckRecoveryProtocol(names[0].Identity, Check, Reject);
        CheckResearchCandidates(result with { Players = names }, adapter, Check);
        Check(
            names is [{ PlayerId: 1 }] && names[0].Identity.Display == "Fixture#1234",
            "pinned protobuf wrapper maps sender ID to full BattleTag"
        );
        Reject(() => ReplayPlayerMetadata.Parse(metadata[..^1]), "truncated protobuf field");
        Reject(() => ReplayPlayerMetadata.Parse([10, 255, 255, 255, 255, 127]), "protobuf allocation bound");
        Reject(() => ReplayPlayerMetadata.Parse([0]), "invalid protobuf field number");
        Reject(() => ReplayPlayerMetadata.Parse([8, .. Enumerable.Repeat((byte)255, 10)]), "protobuf varint overflow");
        byte[] duplicateName = [.. player, 18, 12, .. Encoding.UTF8.GetBytes("Fixture#1234")];
        Check(
            ReplayPlayerMetadata.Parse([10, (byte)duplicateName.Length, .. duplicateName]).Count == 0,
            "duplicate identity fields cannot bind a replay sender"
        );
        foreach (int size in new[] { 0, 27, 67, file.Length - 1 })
            Reject(() => ReplayInspector.Inspect(file[..size]), "truncated envelope");
        foreach (int offset in new[] { 28, 32, 36, 40, 44, 68, 72 })
        {
            var broken = (byte[])file.Clone();
            Array.Fill(broken, (byte)255, offset, 4);
            Reject(() => ReplayInspector.Inspect(broken), "allocation bounds");
        }
        var oversized = new byte[ReplayInspector.MaxFileBytes + 1];
        file.CopyTo(oversized, 0);
        try
        {
            ReplayInspector.Inspect(oversized);
            Check(false, "oversized replay accepted");
        }
        catch (InvalidDataException error)
        {
            Check(
                error.Message == "Not a supported Warcraft replay.",
                "file size is rejected before reading the replay header"
            );
        }
        var canceled = new CancellationToken(true);
        try
        {
            ReplayInspector.Inspect(file, canceled);
            Check(false, "cancelled replay was read");
        }
        catch (OperationCanceledException error)
        {
            Check(error.CancellationToken == canceled, "replay honors the supplied cancellation token");
        }
        Reject(() => ReplayInspector.Inspect(FileBytes(Data(Commands(sync[..^2])))), "truncated sync");
        Reject(() => ReplayInspector.Inspect(FileBytes(Data([0x88, .. Commands(sync)]))), "unknown top-level frame");
        Reject(
            () => ReplayInspector.Inspect(FileBytes(Data(Commands([0x78, 0xff, 0, 0, 0, 0, 0, 0])))),
            "invalid UTF-8"
        );
        Reject(
            () => ReplayInspector.Inspect(FileBytes(Data(Commands([0x78, .. Enumerable.Repeat((byte)65, 50)])))),
            "unterminated string"
        );
        string path = Path.Combine(Path.GetTempPath(), "Replay-" + Guid.NewGuid().ToString("N") + ".w3g");
        try
        {
            File.WriteAllBytes(path, file);
            var reopened = ReplayInspector.Read(path);
            Check(
                reopened.Sha256 == original.Sha256 && reopened.ContentSha256 == original.ContentSha256,
                "the saved replay and the byte array yield the same file and content hashes"
            );
        }
        finally
        {
            File.Delete(path);
        }
        Console.WriteLine($"{checks} replay checks passed.");
    }
}
