using System.Text;
using System.Text.Json;
using Wc3.Mpq;
using static Wc3.Mpq.MpqFileFlags;

internal static class MpqTests
{
    private static int checks;

    internal static void Run()
    {
        checks = 0;
        Check(MpqCrypto.Hash("(hash table)"u8, 3) == 0xC3AF3770, "known hash table key");
        Check(MpqCrypto.Hash("(block table)"u8, 3) == 0xEC83B3A3, "known block table key");
        Storage();
        DumpStream();
        HeadersAndBlocks();
        NamesAndProbes();
        ListfileLimits();
        MalformedChunks();
        CodecVectors();
        ProtectedMaps();
        KeyRecovery();
        LimitsAndOwnership();
        LargeMemberDirectory();
        OversizedDirectoryReads();
        LocalMapMetadataTests.Run(Check);
        MapFolderReviewTests.Run(Check).GetAwaiter().GetResult();
        Fuzz();
        Console.WriteLine($"{checks} MPQ checks passed");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
        checks++;
        Console.WriteLine($"PASS {description}");
    }

    private static T Expect<T>(Action action)
        where T : MpqException
    {
        try
        {
            action();
        }
        catch (T ex)
        {
            return ex;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static MpqArchive Open(byte[] bytes, MpqLimits? limits = null, params string[] names) =>
        MpqArchive.Open(new MemoryStream(bytes, writable: false), limits: limits, knownNames: names);

    private static bool Has(MpqArchive archive, MpqNoteCode code) => archive.Notes.Any(n => n.Code == code);

    private static void DumpStream()
    {
        var fixture = new MpqFixtureWriter
        {
            PrefixBytes = 512,
            MapPrefix = true,
            Slots = 16,
        };
        fixture.Add("war3map.j", [0, 10, 255, 123]);
        fixture.Add("war3map.j", []);
        fixture.Add("orphan", [13, 10]);
        fixture.Add("locked", [1, 2, 3, 4], Encrypted);
        fixture.ChangeHashTable = table =>
        {
            for (int slot = 0; slot < 16; slot++)
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(slot * 16 + 12)) == 2)
                    MpqFixtureWriter.Set(table, slot * 16 + 12, uint.MaxValue - 1);
        };
        using var archive = Open(fixture.Build());
        using var output = new MemoryStream();
        MpqDump.Write(archive, output);
        output.Position = 0;

        JsonElement Record(string type)
        {
            using var line = new MemoryStream();
            int value;
            while ((value = output.ReadByte()) >= 0 && value != 10)
                line.WriteByte((byte)value);
            Check(value == 10, "dump JSON record ends with LF");
            using var document = JsonDocument.Parse(line.ToArray());
            Check(document.RootElement.GetProperty("type").GetString() == type, $"dump {type} record in order");
            return document.RootElement.Clone();
        }

        var header = Record("archive");
        Check(
            header.GetProperty("format").GetInt32() == 1
                && header.GetProperty("members").GetInt32() == 4
                && header.GetProperty("header").GetProperty("archive_offset").GetInt64() == 512
                && header
                    .GetProperty("notes")
                    .EnumerateArray()
                    .Any(n =>
                        n.GetProperty("code").GetString() == "UnreferencedBlock"
                        && n.GetProperty("block").GetUInt32() == 2
                        && n.GetProperty("message").GetString()!.Length > 0
                    ),
            "dump archive metadata and structured notes"
        );

        foreach (var member in archive.Members)
        {
            var row = Record("member");
            Check(
                row.GetProperty("block").GetUInt32() == member.BlockIndex
                    && row.GetProperty("name").GetString() == member.Name
                    && row.GetProperty("offset").GetInt64() == member.Offset
                    && row.GetProperty("size").GetUInt32() == member.Size
                    && row.GetProperty("packed").GetUInt32() == member.PackedSize
                    && row.GetProperty("flags").GetString() == ((uint)member.Flags).ToString("x8")
                    && row.GetProperty("encrypted").GetBoolean() == member.IsEncrypted
                    && row.GetProperty("key_recovered").GetBoolean() == member.KeyRecovered,
                "dump block metadata"
            );
            bool preferred = member.BlockIndex == 3 || member == archive.Find("war3map.j");
            Check(row.GetProperty("preferred").GetBoolean() == preferred, "dump preferred, shadowed and orphan blocks");
            var hashes = row.GetProperty("hashes");
            Check(
                hashes.GetArrayLength() == member.Hashes.Count
                    && member
                        .Hashes.Select(
                            (h, i) =>
                                hashes[i].GetProperty("a").GetString() == h.HashA.ToString("x8")
                                && hashes[i].GetProperty("b").GetString() == h.HashB.ToString("x8")
                                && hashes[i].GetProperty("locale").GetInt32() == h.Locale
                                && hashes[i].GetProperty("platform").GetInt32() == h.Platform
                                && hashes[i].GetProperty("slot").GetInt64() == h.SlotIndex
                        )
                        .All(matches => matches),
                "dump hash references"
            );
            if (member.BlockIndex == 3)
            {
                Check(
                    row.GetProperty("bytes").ValueKind == JsonValueKind.Null
                        && row.GetProperty("error_kind").GetString() == "unreadable"
                        && row.GetProperty("error").GetString()!.Length > 0,
                    "dump member error has no body"
                );
                continue;
            }
            byte[] body = new byte[row.GetProperty("bytes").GetInt32()];
            output.ReadExactly(body);
            Check(
                body.SequenceEqual(archive.Read(member))
                    && row.GetProperty("error").ValueKind == JsonValueKind.Null
                    && row.GetProperty("error_kind").ValueKind == JsonValueKind.Null,
                "dump exact binary member body"
            );
        }
        var end = Record("end");
        Check(
            end.GetProperty("members").GetInt32() == 4
                && end.GetProperty("read").GetInt32() == 3
                && end.GetProperty("failed").GetInt32() == 1
                && output.ReadByte() == -1,
            "dump final counts and EOF"
        );
    }

    private static void Storage()
    {
        const int sector = MpqFixtureWriter.SectorSize;
        byte[] exact = Enumerable.Repeat((byte)'Q', sector).ToArray();
        byte[] mixed = new byte[2 * sector + 13];
        new Random(71).NextBytes(mixed);
        exact.CopyTo(mixed, sector);

        MpqFileFlags[] modes =
        [
            0,
            SingleUnit,
            Compressed,
            Compressed | SingleUnit,
            Encrypted,
            Encrypted | SingleUnit,
            Encrypted | Compressed,
            Encrypted | KeyAdjusted | Compressed | SingleUnit,
            Encrypted | KeyAdjusted | Compressed | SectorChecksums,
        ];
        foreach (MpqFileFlags flags in modes)
        {
            bool map = !flags.HasFlag(SingleUnit);
            var fixture = new MpqFixtureWriter { PrefixBytes = sector, MapPrefix = map };
            fixture.Add(@"folder\exact", exact, flags);
            fixture.Add(@"folder\mixed", mixed, flags);
            fixture.AddListfile(@"folder\exact", @"folder\mixed");
            using var archive = Open(fixture.Build());
            Check(
                archive.Header.HasHm3wHeader == map
                    && archive.Header.ArchiveOffset == sector
                    && archive.Header.SectorSize == sector,
                $"map header and sector size for {flags}"
            );
            Check(archive.Read(archive.Find("FOLDER/exact")!).SequenceEqual(exact), $"exact sector for {flags}");
            Check(
                archive.Read(archive.Find("folder/mixed")!).SequenceEqual(mixed),
                $"mixed sectors and short tail for {flags}"
            );
        }

        byte[] large = new byte[40000];
        new Random(119).NextBytes(large.AsSpan(0, 20000));
        var buffered = new MpqFixtureWriter { Slots = 2063 };
        string lateSlot = Enumerable
            .Range(0, 10000)
            .Select(n => $"large-{n}")
            .First(n => MpqCrypto.Hash(Encoding.ASCII.GetBytes(n), 0) % 2063 >= 2048);
        buffered.Add(lateSlot, large, Compressed | SingleUnit | Encrypted);
        using var refills = Open(buffered.Build(), null, lateSlot);
        Check(
            refills.Members.Single().PackedSize > 8192 && refills.Read(refills.Find(lateSlot)!).SequenceEqual(large),
            "table and chunk ciphers preserve state across buffer refills"
        );

        var empty = new MpqFixtureWriter();
        empty.Add("unused", []);
        empty.Add("empty", [], Compressed);
        using var archiveWithEmpty = Open(empty.Build(), null, "empty");
        Check(
            archiveWithEmpty.Members.Count == 2 && archiveWithEmpty.Read(archiveWithEmpty.Find("empty")!).Length == 0,
            "both existing empty blocks remain visible"
        );
    }

    private static void HeadersAndBlocks()
    {
        var fixture = new MpqFixtureWriter();
        fixture.Add("war3map.j", "code"u8.ToArray());
        fixture.Add("unknown", "bytes"u8.ToArray());
        fixture.ChangeHeader = header =>
        {
            MpqFixtureWriter.Set(header, 8, 42);
            MpqFixtureWriter.Set(header, 12, 1);
            // Only the block count lies: the game probes by the declared hash
            // table size, so a map with a forged one does not load at all.
            MpqFixtureWriter.Set(header, 28, uint.MaxValue);
        };
        using var archive = Open(fixture.Build());
        Check(
            archive.Header.ArchiveOffset == 0
                && !archive.Header.HasHm3wHeader
                && archive.Header.FormatVersion == 1
                && archive.Header.DeclaredBlockTableEntries == uint.MaxValue
                && archive.Header.EffectiveBlockTableEntries == 2
                && archive.Header.EffectiveHashTableEntries == 8,
            "effective table ranges use physical boundaries"
        );
        Check(
            Has(archive, MpqNoteCode.ArchiveSizeMismatch)
                && Has(archive, MpqNoteCode.FormatVersionIgnored)
                && !Has(archive, MpqNoteCode.HashTableClamped)
                && Has(archive, MpqNoteCode.BlockTableClamped),
            "lying header fields recorded"
        );
        Check(
            archive.Members.Count == 2
                && archive.Members[0].Name == "war3map.j"
                && archive.Members[1].Name is null
                && Has(archive, MpqNoteCode.NoListfile)
                && archive.Read(archive.Members[1]).AsSpan().SequenceEqual("bytes"u8),
            "nameless stored member reads without listfile"
        );

        var decoy = new MpqFixtureWriter { PrefixBytes = 1024 };
        decoy.Add("a", [42]);
        byte[] bytes = decoy.Build();
        "MPQ\x1A"u8.CopyTo(bytes);
        "MPQ\x1A"u8.CopyTo(bytes.AsSpan(512));
        MpqFixtureWriter.Set(bytes, 512 + 4, 32);
        MpqFixtureWriter.Set(bytes, 512 + 16, 16000);
        using var later = Open(bytes);
        Check(
            later.Header.ArchiveOffset == 1024
                && later.Notes.Count(n => n.Code == MpqNoteCode.HeaderCandidateSkipped) == 2,
            "short header and out-of-file table candidate skipped"
        );

        var bad = new MpqFixtureWriter { PrefixBytes = 512, MapPrefix = true };
        bad.Add("orphan", [11]);
        bad.Add("offset", [22]);
        bad.Add("size", [33]);
        bad.Add("unpacked", [44]);
        bad.Add("patch", [55], PatchFile | (MpqFileFlags)0x08);
        bad.ChangeHashTable = table =>
        {
            int slot = (int)(MpqCrypto.Hash("orphan"u8, 0) % 10);
            MpqFixtureWriter.Set(table, slot * 16 + 12, 777);
        };
        bad.ChangeBlockTable = table =>
        {
            MpqFixtureWriter.Set(table, 16, 16000);
            MpqFixtureWriter.Set(table, 32 + 4, uint.MaxValue);
            MpqFixtureWriter.Set(table, 48 + 8, 99);
        };
        using var broken = Open(bad.Build());
        Check(
            broken.Members[0].Hashes.Count == 0
                && broken.Read(broken.Members[0])[0] == 11
                && Has(broken, MpqNoteCode.HashBlockOutOfRange)
                && Has(broken, MpqNoteCode.UnreferencedBlock),
            "unreferenced block survives invalid hash index"
        );
        Check(
            broken.Members[1].Offset == 16512
                && broken.Notes.Count(n => n.Code == MpqNoteCode.BlockOutOfFile) == 3
                && broken.Members.Skip(1).Take(3).All(m => !m.IsReadable),
            "out-of-file ranges remain visible"
        );
        Check(
            Has(broken, MpqNoteCode.UnknownFlags)
                && broken.Members[4].Flags == Exists
                && broken.Read(broken.Members[4])[0] == 55,
            "Warcraft strips unknown and patch flags"
        );
    }

    private static void NamesAndProbes()
    {
        var fixture = new MpqFixtureWriter();
        fixture.Add("same", [1], locale: 1033);
        fixture.Add("same", [2], locale: 0);
        fixture.Add("other", [3], locale: 1031);
        fixture.Add("other", [4], locale: 1033);
        fixture.Add("secret", [5, 6, 7, 8], Encrypted | KeyAdjusted);
        fixture.Add("new", [9]);
        fixture.Add("(listfile)", "junk;same\r\njunk\nother\rmore junk"u8.ToArray());
        using var archive = Open(fixture.Build());
        Check(
            archive.Members.Take(4).All(m => m.Name != null)
                && Has(archive, MpqNoteCode.DuplicateName)
                && archive.Find("SAME")?.BlockIndex == 1
                && archive.Find("other")?.BlockIndex == 2,
            "neutral locale preferred, otherwise first in probe order"
        );
        Check(
            archive.Find("junk") is null && Has(archive, MpqNoteCode.ListfileIncomplete),
            "junk and mixed listfile separators tolerated"
        );
        MpqMember secret = archive.Members[4];
        Check(
            secret.IsEncrypted
                && !secret.IsReadable
                && secret.NotReadableReason != null
                && Expect<MpqReadException>(() => archive.Read(secret)).Message.Length > 0,
            "unknown encryption key reported"
        );
        archive.AddNames(["secret"]);
        Check(
            secret.IsReadable && archive.Read(secret).SequenceEqual(new byte[] { 5, 6, 7, 8 }),
            "late name unlocks adjusted key"
        );

        var encodings = new MpqFixtureWriter();
        encodings.Add(Encoding.Latin1.GetBytes(@"d\café"), [9, 1, 2, 3, 5], Encrypted);
        encodings.Add(@"d\café", [8, 1, 2, 3, 5], Encrypted);
        encodings.Add("raw-ä"u8.ToArray(), [11, 12, 13, 14], Encrypted);
        encodings.Add("(listfile)", "raw-ä"u8.ToArray());
        using var text = Open(encodings.Build(), null, "d/café");
        Check(
            text.Members.Take(3).Select(m => text.Read(m)[0]).SequenceEqual(new byte[] { 9, 8, 11 }),
            "byte-specific keys from Latin-1, UTF-8 and listfile"
        );

        // Choose a name that probes from slot 4 to slot 0 on a five-slot table.
        string wrap = Enumerable
            .Range(0, 1000)
            .Select(n => $"wrap{n}")
            .First(n => MpqCrypto.Hash(Encoding.ASCII.GetBytes(n), 0) % 5 == 4);
        var probe = new MpqFixtureWriter { Slots = 5 };
        probe.Add(wrap, [17]);
        probe.ChangeHashTable = table => table.AsSpan(64, 16).CopyTo(table);
        using (var aliases = Open(probe.Build(), null, wrap))
            Check(
                aliases.Members[0].Hashes.Count == 2 && aliases.ScriptCandidates(wrap).Single() == aliases.Find(wrap),
                "multiple hash references retained and candidates deduplicated"
            );
        probe.ChangeHashTable = table =>
        {
            table.AsSpan(64, 16).CopyTo(table);
            MpqFixtureWriter.Set(table, 64 + 12, uint.MaxValue - 1);
        };
        using (var deleted = Open(probe.Build()))
            Check(deleted.Find(wrap) != null, "non-power-of-two probe wraps past a deleted slot");
        probe.ChangeHashTable = table =>
        {
            table.AsSpan(64, 16).CopyTo(table);
            MpqFixtureWriter.Set(table, 64 + 12, uint.MaxValue);
        };
        using var stopped = Open(probe.Build());
        Check(
            stopped.Find(wrap) is null && stopped.Members.Single().Hashes.Count == 1,
            "never-used slot terminates probe"
        );

        // In a six-slot Warcraft table, a probe starting at slot 5 wraps to
        // slot 4. An identical hash in slot 0 belongs to a different group.
        var grouped = new MpqFixtureWriter
        {
            Slots = 6,
            PrefixBytes = 512,
            MapPrefix = true,
        };
        const string groupedName = "group9"; // Both modulo 6 and mask 5 give slot 5.
        grouped.Add(groupedName, [11]); // The fixture writer places this block's hash in slot 5.
        grouped.Add(groupedName, [22]); // Its duplicate lands in slot 0.
        grouped.ChangeHashTable = table =>
        {
            table.AsSpan(5 * 16, 16).CopyTo(table.AsSpan(4 * 16));
            MpqFixtureWriter.Set(table, 5 * 16 + 12, uint.MaxValue - 1);
        };
        using var map = Open(grouped.Build());
        Check(
            map.Find(groupedName) == map.Members[0]
                && map.ScriptCandidates(groupedName).SequenceEqual([map.Members[0]])
                && map.Members[1].Hashes.Count == 1
                && map.Members[1].Name == null,
            "Warcraft probe wraps inside its group while retaining the unreachable block"
        );
    }

    private static void ListfileLimits()
    {
        const int cap = 4 * 1024 * 1024;
        byte[] large = new byte[cap + 32];
        Array.Fill(large, (byte)'x');
        "early;"u8.CopyTo(large);
        ";ghost-more;late"u8.CopyTo(large.AsSpan(cap - 6));
        var fixture = new MpqFixtureWriter();
        fixture.Add("early", [1]);
        fixture.Add("ghost", [2]);
        fixture.Add("late", [3]);
        fixture.Add("(listfile)", large, SingleUnit | Compressed | Encrypted);
        using var archive = Open(fixture.Build());
        Check(
            archive.Members[0].Name == "early"
                && archive.Members[1].Name is null
                && archive.Members[2].Name is null
                && Has(archive, MpqNoteCode.ListfileIncomplete),
            "oversized listfile contributes complete names inside the byte limit"
        );

        var lines = new MpqFixtureWriter();
        lines.Add("early", [1]);
        lines.Add("late", [2]);
        lines.AddListfile(["early", .. Enumerable.Repeat("junk", 11), "late"]);
        using var capped = Open(lines.Build(), new MpqLimits { Members = 3 });
        Check(
            capped.Members[0].Name == "early"
                && capped.Members[1].Name is null
                && Has(capped, MpqNoteCode.ListfileIncomplete),
            "listfile stops at four lines per allowed member"
        );
    }

    private static void MalformedChunks()
    {
        byte[] data = new byte[1536];
        void Fails(string label, MpqFileFlags flags, Func<byte[], byte[]> change, uint size)
        {
            var fixture = new MpqFixtureWriter();
            fixture.Add("file", data, flags, changePayload: change);
            fixture.ChangeBlockTable = b => MpqFixtureWriter.Set(b, 8, size);
            using var archive = Open(fixture.Build());
            Expect<MpqReadException>(() => archive.Read(archive.Members.Single()));
            Check(true, label);
        }

        Fails("overlong zlib output", Compressed | SingleUnit, bytes => bytes, 1500);
        Fails("short zlib output", Compressed | SingleUnit, bytes => bytes, 1600);
        Fails("truncated zlib trailer", Compressed | SingleUnit, bytes => bytes[..^1], 1536);
        Fails(
            "decreasing sector offsets",
            Compressed,
            bytes =>
            {
                MpqFixtureWriter.Set(bytes, 8, 16);
                return bytes;
            },
            1536
        );
        Fails("sector table outside packed data", Compressed, bytes => bytes[..2], 1536);
        Fails(
            "final offset outside packed data",
            Compressed,
            bytes =>
            {
                MpqFixtureWriter.Set(bytes, 12, uint.MaxValue);
                return bytes;
            },
            1536
        );

        foreach (bool writtenChecksum in new[] { true, false })
        {
            var fixture = new MpqFixtureWriter();
            fixture.Add("file", data, Compressed | (writtenChecksum ? SectorChecksums : 0));
            var flags = Exists | Compressed | (writtenChecksum ? 0 : SectorChecksums);
            fixture.ChangeBlockTable = b => MpqFixtureWriter.Set(b, 12, (uint)flags);
            using var archive = Open(fixture.Build());
            Check(
                archive.Read(archive.Members.Single()).SequenceEqual(data)
                    && Has(archive, MpqNoteCode.SectorTableAdjusted),
                $"checksum flag disagrees with table, extra entry {writtenChecksum}"
            );
        }

        var lzma = new MpqFixtureWriter();
        lzma.Add("file", data, Compressed | SingleUnit, changePayload: _ => [0x12, 0]);
        using var unsupported = Open(lzma.Build());
        Check(
            Expect<MpqUnsupportedException>(() => unsupported.Read(unsupported.Members[0])).Codec == "LZMA",
            "LZMA retains its distinct unsupported result"
        );
    }

    // Two hand-built BZh1 blocks with fixed-width canonical codes, followed by
    // their combined CRC. Block one represents 64 'A' bytes via RLE1. Block
    // two represents 350 'AB' pairs and crosses the first randomisation toggle.
    private static readonly byte[] BzipVector =
    [
        66,
        90,
        104,
        49,
        49,
        65,
        89,
        38,
        83,
        89,
        68,
        134,
        240,
        56,
        0,
        0,
        2,
        12,
        0,
        0,
        4,
        32,
        0,
        32,
        0,
        33,
        0,
        130,
        11,
        49,
        65,
        89,
        38,
        83,
        89,
        181,
        248,
        202,
        41,
        128,
        0,
        20,
        132,
        0,
        56,
        0,
        32,
        0,
        33,
        128,
        96,
        108,
        130,
        72,
        33,
        130,
        73,
        4,
        65,
        119,
        36,
        83,
        133,
        9,
        3,
        207,
        82,
        165,
        144,
    ];

    private static byte[] BzipPlain() =>
        [.. Enumerable.Repeat((byte)'A', 64), .. Enumerable.Range(0, 700).Select(i => (byte)('A' + i % 2))];

    private static byte[] Decode(byte mask, byte[] packed, int size, bool implode = false)
    {
        byte[] stream = implode ? packed : [mask, .. packed];
        using var source = new MpqChunkInput(new MemoryStream(stream), stream.Length, null);
        byte[] output = new byte[size];
        MpqCodecs.Decode(source, implode ? Imploded : Compressed, output, size);
        return output;
    }

    private static void CodecVectors()
    {
        // RFC 1950 header, a final stored DEFLATE block and Adler-32 of ABC.
        byte[] zlib = [0x78, 1, 1, 3, 0, 0xfc, 0xff, 65, 66, 67, 1, 0x8d, 0, 0xc7];
        Check(Decode(2, zlib, 3).AsSpan().SequenceEqual("ABC"u8), "fixed zlib stored-block vector");

        byte[] literal = [0, 4, 130, 8, 5, 252, 3];
        byte[] ascii = [1, 5, 226, 240, 13, 2, 254, 1];
        byte[] binary = [0, 6, 130, 194, 55, 16, 240, 15];
        byte[] repeated = Enumerable.Repeat((byte)'A', 32).ToArray();
        Check(
            MpqFixtureWriter.Dcl("AB"u8.ToArray(), 4).SequenceEqual(literal)
                && Decode(8, literal, 2).AsSpan().SequenceEqual("AB"u8),
            "DCL literal-only binary, 1 KiB dictionary"
        );
        Check(
            MpqFixtureWriter.Dcl([65], 5, true, true).SequenceEqual(ascii)
                && Decode(8, ascii, 32).SequenceEqual(repeated),
            "DCL ASCII, 2 KiB dictionary, overlapping match"
        );
        Check(
            MpqFixtureWriter.Dcl([65], 6, repeat: true).SequenceEqual(binary)
                && Decode(0, binary, 32, true).SequenceEqual(repeated),
            "unmasked implode, 4 KiB dictionary"
        );

        byte[] sparse = [0, 0, 0, 35, 128, 88, 29, 129, 89, 90];
        byte[] sparsePlain = [88, .. new byte[32], 89, 90];
        Check(
            MpqFixtureWriter.SparseRun([88], 32, [89, 90]).SequenceEqual(sparse)
                && Decode(32, sparse, 35).SequenceEqual(sparsePlain),
            "sparse literals and zero run"
        );
        Check(Decode(32, [0, 0, 0, 3, 127], 3).SequenceEqual(new byte[3]), "sparse terminal zero run clipped");

        byte[] mono = [0, 1, 0, 0, 1, 0x41, 0x80];
        byte[] stereo = [0, 1, 0xe8, 3, 0x18, 0xfc, 0x81, 0x41, 0x80];
        Check(
            Decode(0x40, mono, 8).SequenceEqual(new byte[] { 0, 0, 0xe5, 2, 0, 0, 0, 0 }),
            "ADPCM signed deltas and repeat"
        );
        Check(
            Decode(0x80, stereo, 8).SequenceEqual(new byte[] { 0xe8, 3, 0x18, 0xfc, 0xb2, 0xfd, 0x18, 0xfc }),
            "ADPCM stereo step change retains channel"
        );
        byte[] silence = MpqFixtureWriter.AdpcmSilence(1, 32);
        byte[] huffman =
        [
            1,
            119,
            119,
            219,
            237,
            118,
            187,
            221,
            110,
            183,
            219,
            237,
            118,
            187,
            221,
            110,
            183,
            219,
            237,
            118,
            187,
            221,
            110,
            183,
            219,
            237,
            118,
            187,
            221,
            110,
            99,
            4,
        ];
        Check(
            MpqFixtureWriter.HuffmanAudio(silence).SequenceEqual(huffman)
                && Decode(1, huffman, silence.Length).SequenceEqual(silence),
            "Huffman binary distribution and termination"
        );
        byte[] adaptive = [0, 17, 36, 169, 144, 130, 179, 4];
        byte[] adaptivePlain = [0, 65, 65, 255, 66, 65, 0, 66, 66, 66, 0, 65];
        Check(Decode(1, adaptive, 12).SequenceEqual(adaptivePlain), "sparse Huffman escapes and sibling swaps");
        Check(Decode(0x41, huffman, 64).SequenceEqual(new byte[64]), "Huffman then ADPCM mono");
        Check(
            Decode(16, BzipVector, 764).SequenceEqual(BzipPlain()),
            "multi-block bzip2 including randomized data and both CRCs"
        );
        byte[] compressed = MpqFixtureWriter.Chunk(new byte[256], true);
        Check(
            Decode(0x0A, MpqFixtureWriter.Dcl(compressed[1..], 4), 256).SequenceEqual(new byte[256]),
            "DCL then zlib"
        );

        // Three masks alternate through the caller's second-sector output slice.
        byte[] sparseSector = [0, 0, 2, 0, 127, 127, 127, 119];
        using var deflated = new MemoryStream();
        using (
            var encoder = new System.IO.Compression.ZLibStream(
                deflated,
                System.IO.Compression.CompressionLevel.Optimal,
                true
            )
        )
            encoder.Write(sparseSector);
        byte[] second = [0x2a, .. MpqFixtureWriter.Dcl(deflated.ToArray(), 4)];
        var chain = new MpqFixtureWriter();
        chain.Add("s", new byte[1024], Compressed, changePayload: _ =>
        {
            byte[] packed = [.. new byte[12 + 512], .. second];
            MpqFixtureWriter.Set(packed, 0, 12);
            MpqFixtureWriter.Set(packed, 4, 524);
            MpqFixtureWriter.Set(packed, 8, (uint)packed.Length);
            return packed;
        });
        using (var archive = Open(chain.Build()))
            Check(
                archive.Read(archive.Members[0]).SequenceEqual(new byte[1024]),
                "DCL, zlib and sparse across a sector boundary"
            );

        (byte Value, byte[] Stream)[] distributions =
        [
            (0, [0x00, 0x09]),
            (0, [0x01, 0x17, 0x23]),
            (9, [0x02, 0x34, 0xE5, 0x02]),
            (0, [0x03, 0x57, 0x0E]),
            (0, [0x04, 0x73, 0x05]),
            (0, [0x05, 0xF2, 0x8C]),
            (0, [0x06, 0x61, 0x0A]),
            (0, [0x07, 0xB9, 0x54]),
            (0, [0x08, 0x4D, 0x54, 0x01]),
        ];
        foreach (var (value, stream) in distributions)
            Check(Decode(1, stream, 1)[0] == value, $"Huffman initial tree {stream[0]}");

        (byte Mask, byte[] Valid, int Size, byte[] Corrupt)[] malformed =
        [
            (1, huffman, silence.Length, [9]),
            (2, zlib, 3, [0xff, 0xff]),
            (8, ascii, 32, [0, 3]),
            (16, BzipVector, 764, [.. BzipVector[..10], (byte)(BzipVector[10] ^ 1), .. BzipVector[11..]]),
            (32, sparse, 35, [0xff, 0xff, 0xff, 0xff, 0]),
            (64, mono, 8, [0, 32, 0, 0]),
            (128, stereo, 8, [0, 32, 0, 0, 0, 0]),
        ];
        foreach (var (mask, valid, size, corrupt) in malformed)
        {
            Expect<MpqReadException>(() => Decode(mask, valid[..^1], size));
            Expect<MpqReadException>(() => Decode(mask, corrupt, size));
            Check(true, $"truncated and corrupt 0x{mask:X2}");
        }
        byte[] badStreamCrc = (byte[])BzipVector.Clone();
        badStreamCrc[^2] ^= 4;
        Expect<MpqReadException>(() => Decode(16, badStreamCrc, 764));
        Expect<MpqReadException>(() => Decode(16, BzipVector, 763));
        Expect<MpqReadException>(() => Decode(0x41, huffman, 32));
        Expect<MpqReadException>(() => Decode(4, [0], 1));
    }

    private static void ProtectedMaps()
    {
        MpqFixtureWriter Map(int prefix = 512) =>
            new()
            {
                PrefixBytes = prefix,
                MapPrefix = true,
                Slots = 8,
            };

        var header = Map();
        header.Add("war3map.j", [42]);
        foreach (bool wideHeader in new[] { true, false })
        {
            header.ChangeHeader = h => MpqFixtureWriter.Set(h, wideHeader ? 4 : 12, wideHeader ? 44u : 0xB7000000u);
            using var archive = Open(header.Build());
            Check(
                archive.Header.SectorSize == 512
                    && archive.Read(archive.Find("war3map.j")!)[0] == 42
                    && Has(archive, wideHeader ? MpqNoteCode.HeaderSizeIgnored : MpqNoteCode.SectorHighByteIgnored),
                wideHeader ? "44-byte declaration uses the v1 layout" : "sector exponent ignores the high byte"
            );
        }

        header.ChangeHeader = h => MpqFixtureWriter.Set(h, 24, 0xF0000008);
        using (var archive = Open(header.Build()))
            Check(
                archive.Find("war3map.j") != null
                    && archive.Header.EffectiveHashTableEntries == 8
                    && Has(archive, MpqNoteCode.TableCountMasked),
                "probe uses masked hash table count"
            );
        header.ChangeHeader = h => MpqFixtureWriter.Set(h, 12, 17u << 16);
        using (var archive = Open(header.Build()))
            Check(
                archive.Header.SectorSize == 1 << 26 && archive.Read(archive.Members[0])[0] == 42,
                "representable low-byte exponents above sixteen"
            );
        header.ChangeHeader = h =>
        {
            MpqFixtureWriter.Set(h, 4, 44);
            MpqFixtureWriter.Set(h, 8, 1);
        };
        byte[] signed = [.. header.Build(), .. "NGIS"u8.ToArray(), .. new byte[256]];
        using (var archive = Open(signed))
            Check(
                archive.Header.EffectiveArchiveSize == signed.Length - 512 - 260
                    && archive.Unreferenced.Last() == (signed.Length - 260L, 260L),
                "malformed size fallback excludes strong signature"
            );

        var wrapped = new MpqFixtureWriter
        {
            PrefixBytes = 1024,
            MapPrefix = true,
            BlockTableInPrefix = true,
        };
        wrapped.Add("war3map.j", [42]);
        using (var archive = Open(wrapped.Build()))
            Check(
                archive.Header.EffectiveBlockTableOffset == -16
                    && archive.Read(archive.Find("war3map.j")!)[0] == 42
                    && archive.Unreferenced.SequenceEqual(new[] { (512L, 496L) })
                    && Has(archive, MpqNoteCode.TablePositionWrapped),
                "BOBA block table precedes the header and covers part of the prefix"
            );

        var pointer = Map(1536);
        pointer.Add("war3map.j", [42]);
        byte[] decoy = pointer.Build();
        "MPQ\x1B"u8.CopyTo(decoy.AsSpan(512));
        MpqFixtureWriter.Set(decoy, 516, 16);
        MpqFixtureWriter.Set(decoy, 520, 64);
        MpqFixtureWriter.Set(decoy, 524, 16);
        decoy.AsSpan(1536, 32).CopyTo(decoy.AsSpan(576));
        "MPQ\x1A"u8.CopyTo(decoy.AsSpan(1024));
        MpqFixtureWriter.Set(decoy, 1028, 31);
        using (var archive = Open(decoy))
            Check(
                archive.Header.ArchiveOffset == 1536
                    && Has(archive, MpqNoteCode.UserDataIgnored)
                    && Has(archive, MpqNoteCode.HeaderCandidateSkipped),
                "Warcraft ignores user data and undersized aligned header"
            );
        "RIFF"u8.CopyTo(decoy);
        "AVI LIST"u8.CopyTo(decoy.AsSpan(8));
        Expect<MpqFormatException>(() => Open(decoy));
        Check(true, "RIFF AVI LIST rejects an otherwise valid embedded archive");

        var flags = Map();
        flags.Add("war3map.j", [9], SingleUnit | PatchFile | DeleteMarker | Signature);
        flags.ChangeHashTable = table =>
        {
            int slot = (int)(MpqCrypto.Hash("war3map.j"u8, 0) & 7);
            MpqFixtureWriter.Set(table, slot * 16 + 12, 0xF0000000);
        };
        using (var archive = Open(flags.Build()))
            Check(
                archive.Find("war3map.j")?.Flags == (Exists | DeleteMarker | Signature)
                    && Has(archive, MpqNoteCode.BlockIndexMasked)
                    && Has(archive, MpqNoteCode.BlockFlagsMasked),
                "high hash index bits and Warcraft-only file flag mask"
            );

        var invalid = Map();
        invalid.Add("war3map.j", [3]);
        invalid.Add("past", [4]);
        invalid.Add("missing", [5]);
        invalid.ChangeBlockTable = table =>
        {
            MpqFixtureWriter.Set(table, 16, 4096);
            MpqFixtureWriter.Set(table, 44, (uint)Encrypted);
        };
        using (var archive = Open(invalid.Build()))
            Check(
                archive.Members.Count == 2
                    && archive.Members[1].Hashes.Count == 0
                    && !archive.Members[1].IsReadable
                    && Has(archive, MpqNoteCode.HashEntryIgnored),
                "hashes ignore out-of-file and non-existing blocks"
            );
        invalid.ChangeHeader = h => MpqFixtureWriter.Set(h, 4, 44);
        invalid.ChangeBlockTable = b => MpqFixtureWriter.Set(b, 24, 0x80000000);
        using (var archive = Open(invalid.Build(), new MpqLimits { TotalBytes = 4L << 30 }))
            Check(
                archive.Members[1].Hashes.Count == 0 && !archive.Members[1].IsReadable,
                "malformed archive ignores a 2 GiB block for hash resolution"
            );

        var locales = Map();
        locales.Add("s", [0], locale: 1033);
        locales.Add("s", [1]);
        locales.Add("s", [2]);
        locales.Add("s", [3]);
        locales.ChangeHashTable = table =>
        {
            for (int at = 0; at < table.Length; at += 16)
            {
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(at + 12)) == 3)
                    table[at + 10] = 2;
                // The reserved hash flags byte is independent of Platform.
                table[at + 11] = 0x80;
            }
        };
        using (var archive = Open(locales.Build()))
            Check(
                archive.Find("s")?.BlockIndex == 2
                    && Has(archive, MpqNoteCode.NonNeutralHash)
                    && archive.ScriptCandidates("s").Select(m => m.BlockIndex).SequenceEqual(new uint[] { 2, 1, 0, 3 }),
                "last neutral Warcraft match, followed by alternatives in probe order"
            );

        byte[] payload = new byte[900];
        foreach (int extra in new[] { 1, 3, 12, 1024, 1025 })
        {
            var sectors = Map();
            sectors.Add("p", payload, Compressed, changePayload: bytes =>
            {
                const int minimum = 12;
                byte[] padded = [.. bytes[..minimum], .. new byte[extra], .. bytes[minimum..]];
                for (int i = 0; i < minimum; i += 4)
                {
                    uint value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i));
                    MpqFixtureWriter.Set(padded, i, value + (uint)extra);
                }
                return padded;
            });
            using var archive = Open(sectors.Build());
            if (extra > 1024)
                Expect<MpqReadException>(() => archive.Read(archive.Members[0]));
            else
                Check(
                    archive.Read(archive.Members[0]).SequenceEqual(payload)
                        && Has(archive, MpqNoteCode.SectorTableAdjusted),
                    $"tolerated sector offset padding of {extra} bytes"
                );
        }
        foreach (int adjustment in new[] { -1, 1 })
        {
            var sectors = new MpqFixtureWriter { GapBeforeSecondBlock = [0] };
            sectors.Add("p", payload, Compressed);
            sectors.Add("after", [17]);
            sectors.ChangeBlockTable = b =>
            {
                uint packed = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
                MpqFixtureWriter.Set(b, 4, (uint)(packed + adjustment));
            };
            using var archive = Open(sectors.Build());
            Check(
                archive.Read(archive.Members[0]).SequenceEqual(payload)
                    && Has(archive, MpqNoteCode.SectorTableAdjusted),
                $"last sector offset differs from packed size by {adjustment}"
            );
        }

        var impossible = Map();
        impossible.Add("p", payload, Compressed);
        impossible.Add("next", [11]);
        impossible.ChangeBlockTable = b =>
        {
            uint packed = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
            MpqFixtureWriter.Set(b, 4, packed - 1);
            MpqFixtureWriter.Set(b, 16, 32 + packed - 1);
        };
        using (var archive = Open(impossible.Build()))
        {
            Expect<MpqReadException>(() => archive.Read(archive.Members[0]));
            Check(Has(archive, MpqNoteCode.SectorTableInvalid), "understated sector cannot consume its neighbor");
        }

        var gaps = new MpqFixtureWriter
        {
            PrefixBytes = 512,
            GapBeforeSecondBlock = [6, 7, 8],
            Trailer = [9, 10],
        };
        gaps.Add("a", [1, 2]);
        gaps.Add("b", [3, 4]);
        byte[] file = gaps.Build();
        using (var archive = Open(file))
        {
            Check(
                archive.Unreferenced.SequenceEqual(new[] { (0L, 512L), (546L, 3L), ((long)file.Length - 2, 2L) })
                    && archive.ReadRaw(546, 3).SequenceEqual(gaps.GapBeforeSecondBlock)
                    && archive.ReadRaw(file.Length - 2, 2).SequenceEqual(gaps.Trailer),
                "raw prefix, planted gap and trailer"
            );
            Expect<MpqReadException>(() => archive.ReadRaw(long.MaxValue, 1));
            Expect<MpqReadException>(() => archive.ReadRaw(0, -1));
        }
        gaps.ChangeBlockTable = b => MpqFixtureWriter.Set(b, 16, 33);
        using (var archive = Open(gaps.Build()))
            Check(
                archive.Notes.Count(n => n.Code == MpqNoteCode.OverlappingBlocks) == 2,
                "both overlapping physical blocks are identified"
            );
    }

    private static void KeyRecovery()
    {
        byte[] riff = new byte[1029];
        "RIFF"u8.CopyTo(riff);
        MpqFixtureWriter.Set(riff, 4, (uint)riff.Length - 8);
        "WAVE"u8.CopyTo(riff.AsSpan(8));
        byte[] exe = new byte[65];
        MpqFixtureWriter.Set(exe, 0, 0x00905a4d);
        MpqFixtureWriter.Set(exe, 4, 3);
        byte[] xml = "<?xml version=\"1.0\"?>"u8.ToArray();
        (byte[] Data, MpqFileFlags Mode)[] cases =
        [
            (new byte[1029], Compressed | KeyAdjusted),
            (new byte[1029], Compressed | SectorChecksums),
            (riff, KeyAdjusted),
            (riff, SingleUnit | KeyAdjusted),
            (exe, SingleUnit),
            (xml, SingleUnit),
        ];
        foreach (var (data, mode) in cases)
        {
            var fixture = new MpqFixtureWriter();
            fixture.Add("folder/unknown", data, Encrypted | mode);
            using var archive = Open(fixture.Build());
            MpqMember member = archive.Members.Single();
            Check(
                member.Name == null
                    && member.KeyRecovered
                    && member.IsReadable
                    && Has(archive, MpqNoteCode.KeyRecovered)
                    && archive.Read(member).SequenceEqual(data),
                $"unnamed {mode} key recovered for {data.Length} bytes"
            );
        }
        var falseTable = new MpqFixtureWriter();
        falseTable.Add("unknown", new byte[1029], Compressed | Encrypted, changePayload: bytes =>
        {
            // Leave both crib words intact and spoil a subsequent decrypted offset.
            bytes[11] ^= 0x80;
            return bytes;
        });
        using (var archive = Open(falseTable.Build()))
            Check(!archive.Members[0].KeyRecovered, "two matching key crib words require a valid remaining table");

        foreach (var mode in new[] { SingleUnit, Compressed })
        {
            var fixture = new MpqFixtureWriter();
            fixture.Add("unknown", new byte[777], Encrypted | mode, changePayload: _ => new byte[777]);
            using var archive = Open(fixture.Build());
            Check(!archive.Members[0].KeyRecovered && !archive.Members[0].IsReadable, "garbage does not yield a key");
            Expect<MpqReadException>(() => archive.Read(archive.Members[0]));
        }
    }

    private static void LimitsAndOwnership()
    {
        var fixture = new MpqFixtureWriter();
        fixture.Add("a", new byte[1024], SingleUnit | Compressed);
        fixture.Add("b", new byte[1024], SingleUnit | Compressed);
        byte[] bytes = fixture.Build();
        Expect<MpqLimitException>(() => Open(bytes, new MpqLimits { Members = 1 }));
        Expect<MpqLimitException>(() => Open(bytes, new MpqLimits { TotalBytes = bytes.Length - 1 }));
        Expect<MpqLimitException>(() => Open(bytes, new MpqLimits { TotalBytes = 1500 }));
        using var small = Open(bytes, new MpqLimits { MemberBytes = 16 });
        Expect<MpqLimitException>(() => small.Read(small.Members[0]));
        Check(true, "file, member count, sum and per-read size limits");

        using var stream = new MemoryStream(bytes);
        MpqArchive.Open(stream, leaveOpen: true).Dispose();
        Check(stream.CanRead, "borrowed stream remains open");
        MpqArchive.Open(stream).Dispose();
        Check(!stream.CanRead, "owned stream closes");
        using var invalid = new MemoryStream(new byte[7]);
        Expect<MpqFormatException>(() => MpqArchive.Open(invalid));
        Check(!invalid.CanRead, "failed open closes owned stream");
    }

    private static void LargeMemberDirectory()
    {
        var large = new MpqFixtureWriter { Slots = 131_072 };
        for (int i = 0; i < 65_536; i++)
            large.Add($"entry-{i}", []);
        byte[] bytes = large.Build();
        using (var archive = Open(bytes))
            Check(
                archive.Members.Count == 65_536 && archive.DumpMembers.Count == archive.Members.Count,
                "all 65,536 live members fit the full scan budget"
            );
        Expect<MpqLimitException>(() =>
            Open(bytes, new MpqLimits { Members = 65_535, ScanScriptsOnExpansionLimit = true })
        );

        var protectedMap = new MpqFixtureWriter { MapPrefix = true, PrefixBytes = 512 };
        protectedMap.Add("asset", new byte[12_000], Compressed);
        protectedMap.Add("war3map.j", "neutral"u8.ToArray(), Encrypted);
        protectedMap.Add("war3map.j", "localized"u8.ToArray(), Encrypted, locale: 0x409);
        protectedMap.Add(@"scripts\war3map.lua", new byte[4000], Compressed);
        byte[] map = protectedMap.Build();
        var limits = new MpqLimits
        {
            TotalBytes = map.Length,
            MemberBytes = 3_000,
            ScanScriptsOnExpansionLimit = true,
        };
        using var partial = Open(map, limits);
        Check(
            partial.Members.Count == 4
                && partial.DumpMembers.Select(m => m.BlockIndex).SequenceEqual(new uint[] { 1, 2 })
                && partial.Read(partial.DumpMembers[0]).SequenceEqual("neutral"u8.ToArray())
                && partial.Read(partial.DumpMembers[1]).SequenceEqual("localized"u8.ToArray()),
            "an excessive expansion total retains readable neutral and localized scripts within the original byte limits"
        );
        Expect<MpqLimitException>(() => partial.Read(partial.Members[3]));
        Expect<MpqLimitException>(() => Open(map, limits with { ScanScriptsOnExpansionLimit = false }));
    }

    private static void OversizedDirectoryReads()
    {
        var fixture = new MpqFixtureWriter
        {
            MapPrefix = true,
            PrefixBytes = 512,
            Slots = 16,
        };
        fixture.Add("decoy", [1], Compressed);
        fixture.Add("large", new byte[5000], Compressed);
        fixture.Add("unknown-key", [1, 2, 3], Encrypted);
        fixture.Add("war3map.j", "main script"u8.ToArray(), Encrypted);
        fixture.Add("hidden", new byte[300], Compressed | Encrypted);
        fixture.Add("full", "ABCDE"u8.ToArray());
        fixture.Add("short", new byte[3]);
        fixture.Add("invalid-layout", new byte[512], Compressed, changePayload: data =>
        {
            MpqFixtureWriter.Set(data, 0, uint.MaxValue);
            return data;
        });
        fixture.ChangeBlockTable = table =>
        {
            MpqFixtureWriter.Set(table, 8, uint.MaxValue);
            table.AsSpan(5 * 16, 4).CopyTo(table.AsSpan(6 * 16));
        };
        byte[] bytes = fixture.Build();
        var limits = new MpqLimits
        {
            TotalBytes = bytes.Length,
            MemberBytes = 6000,
            ScanMembersOnExpansionLimit = true,
        };
        using var archive = Open(bytes, limits);
        Check(
            archive.Members.Count == 8
                && archive.DumpMembers.Select(m => m.BlockIndex).SequenceEqual(new uint[] { 3, 4, 5, 6 }),
            "oversized directory prioritizes the named script and admits smaller unnamed members after a budget refusal"
        );
        Check(
            archive.Members[4].KeyRecovered && archive.Read(archive.Members[4]).SequenceEqual(new byte[300]),
            "unnamed encrypted data is decoded after key recovery in an oversized directory"
        );
        Check(
            archive.Read(archive.Members[5]).SequenceEqual("ABCDE"u8.ToArray())
                && archive.Read(archive.Members[6]).SequenceEqual("ABC"u8.ToArray()),
            "different decoded views of the same physical start retain their own contents"
        );
        Check(
            archive.SkippedReasons.Count == 4
                && archive.SkippedReasons.Values.All(n => n == 1)
                && archive.SkippedReasons.ContainsKey("Invalid first sector offset.")
                && archive.SkippedReasons.ContainsKey("Scan byte budget exhausted"),
            "unreadable, over-limit, invalid-layout and over-budget blocks are accounted separately"
        );

        var repeated = new MpqFixtureWriter { Slots = 256 };
        repeated.Add("payload", new byte[50_000], Compressed);
        for (int i = 1; i < 70; i++)
            repeated.Add($"alias-{i}", []);
        repeated.ChangeBlockTable = table =>
        {
            for (int offset = 16; offset < table.Length; offset += 16)
                table.AsSpan(0, 16).CopyTo(table.AsSpan(offset));
        };
        byte[] aliases = repeated.Build();
        using var limited = Open(aliases, limits with { MemberBytes = 50_000, TotalBytes = aliases.Length });
        Check(
            limited.DumpMembers.Count == 0
                && limited.SkippedReasons.Values.Sum() == 70
                && limited.SkippedReasons.ContainsKey("Sector table probe byte budget exhausted")
                && limited.SkippedReasons.ContainsKey("Scan byte budget exhausted"),
            "repeated plausible sector tables have a separate finite probe budget"
        );
    }

    private static void Fuzz()
    {
        var random = new Random(0x4D5051);
        var seeds = new List<byte[]>();
        foreach (bool prefix in new[] { true, false })
        {
            var fixture = new MpqFixtureWriter { PrefixBytes = prefix ? 512 : 0, MapPrefix = prefix };
            fixture.Add("war3map.j", new byte[1291], Compressed | Encrypted | KeyAdjusted);
            fixture.Add("file", new byte[517], prefix ? Compressed : Compressed | SingleUnit);
            fixture.AddListfile("file");
            seeds.Add(fixture.Build());
        }

        void CodecSeed(byte mask, byte[] data, byte[] packed, bool implode = false)
        {
            var fixture = new MpqFixtureWriter();
            byte[] payload = implode ? packed : [mask, .. packed];
            fixture.Add("war3map.j", data, SingleUnit | (implode ? Imploded : Compressed), changePayload: _ => payload);
            byte[] seed = fixture.Build();
            using var archive = Open(seed);
            Check(
                payload.Length < data.Length && archive.Read(archive.Members[0]).SequenceEqual(data),
                $"valid fuzz seed 0x{mask:X2}"
            );
            seeds.Add(seed);
        }
        byte[] mono = MpqFixtureWriter.AdpcmSilence(1, 32);
        byte[] stereo = MpqFixtureWriter.AdpcmSilence(2, 32);
        byte[] repeat = Enumerable.Repeat((byte)'A', 32).ToArray();
        CodecSeed(1, [0, 65, 65, 255, 66, 65, 0, 66, 66, 66, 0, 65], [0, 17, 36, 169, 144, 130, 179, 4]);
        CodecSeed(1, mono, MpqFixtureWriter.HuffmanAudio(mono));
        CodecSeed(8, repeat, MpqFixtureWriter.Dcl([65], 5, true, true));
        CodecSeed(8, repeat, MpqFixtureWriter.Dcl([65], 6, repeat: true), implode: true);
        CodecSeed(16, BzipPlain(), BzipVector);
        CodecSeed(32, new byte[100], MpqFixtureWriter.SparseRun([], 100, []));
        CodecSeed(64, new byte[64], mono);
        CodecSeed(128, new byte[128], stereo);
        CodecSeed(0x41, new byte[64], MpqFixtureWriter.HuffmanAudio(mono));
        CodecSeed(0x0A, new byte[512], MpqFixtureWriter.Dcl(MpqFixtureWriter.Chunk(new byte[512], true)[1..], 4));

        var limits = new MpqLimits
        {
            MemberBytes = 8192,
            Members = 32,
            TotalBytes = 65536,
        };
        for (int iteration = 0; iteration < 3000; iteration++)
        {
            byte[] bytes = (byte[])seeds[iteration % seeds.Count].Clone();
            int changes = random.Next(1, 6);
            for (int i = 0; i < changes; i++)
            {
                int at = random.Next(bytes.Length);
                if (random.Next(2) == 0)
                    bytes[at] ^= (byte)(1 << random.Next(8));
                else
                    random.NextBytes(bytes.AsSpan(at, Math.Min(bytes.Length - at, random.Next(1, 17))));
            }
            try
            {
                using var archive = Open(bytes, limits);
                foreach (MpqMember member in archive.Members)
                {
                    try
                    {
                        archive.Read(member);
                    }
                    catch (MpqException)
                    {
                        // A bad member must not prevent visiting later members.
                    }
                }
            }
            catch (MpqException)
            {
                // Invalid archive or hostile declarations rejected at open.
            }
        }
        Check(true, "3000 reproducible mutations yield only MPQ errors");
    }
}
