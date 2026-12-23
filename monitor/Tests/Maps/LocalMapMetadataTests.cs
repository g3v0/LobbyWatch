using System.Text;
using LobbyWatch;
using Wc3.Mpq;

internal static class LocalMapMetadataTests
{
    static byte[] Header(string title)
    {
        byte[] header = new byte[512];
        "HM3W"u8.CopyTo(header);
        Encoding.UTF8.GetBytes(title).CopyTo(header, 8);
        return header;
    }

    static byte[] MapInfo(uint version, string title)
    {
        byte[] info = new byte[2048];
        MpqFixtureWriter.Set(info, 0, version);
        int titleOffset = version switch
        {
            >= 27 => 28,
            >= 16 => 12,
            _ => 4,
        };
        Encoding.UTF8.GetBytes(title).CopyTo(info, titleOffset);
        return info;
    }

    static byte[] Archive(string title, uint version = 31, int? slots = null)
    {
        var fixture = new MpqFixtureWriter { Slots = slots };
        fixture.Add("war3map.w3i", MapInfo(version, title), MpqFileFlags.Compressed);
        fixture.Add("war3map.wts", "\uFEFFSTRING 1\r\n{\r\nDefault title\r\n}\r\n"u8.ToArray());
        fixture.Add("war3map.wts", "STRING 1\n// optional comment\n{\nNom français\n}\n"u8.ToArray(), locale: 0x40c);
        return fixture.Build();
    }

    static (string Title, string Source) Title(byte[] map, ushort locale = 0)
    {
        using var stream = new MemoryStream(map);
        return MpqArchive.ReadMapTitle(stream, locale);
    }

    static (string Title, string Source, string HeaderTitle) Titles(byte[] map, ushort locale = 0)
    {
        using var stream = new MemoryStream(map);
        return MpqArchive.ReadMapTitles(stream, locale);
    }

    static byte[] StringTableArchive(string strings)
    {
        var fixture = new MpqFixtureWriter();
        fixture.Add("war3map.w3i", MapInfo(33, "TRIGSTR_001"));
        fixture.Add("war3map.wts", Encoding.UTF8.GetBytes(strings), MpqFileFlags.Compressed);
        return fixture.Build();
    }

    static void CheckSelectedMap(Action<bool, string> check)
    {
        foreach (uint version in new uint[] { 18, 25, 31, 39 })
        {
            var fixture = new MpqFixtureWriter();
            var info = MapInfo(version, "Island");
            int offset = (version >= 27 ? 28 : 12) + "Island".Length + 1;
            void Write(string value)
            {
                var encoded = Encoding.UTF8.GetBytes(value);
                encoded.CopyTo(info, offset);
                offset += encoded.Length + 1;
            }
            Write("TRIGSTR_001");
            Write("TRIGSTR_002");
            Write("2–6");
            MpqFixtureWriter.Set(info, offset + 48, 96);
            MpqFixtureWriter.Set(info, offset + 52, 128);
            offset += version >= 39 ? 69 : 65;
            if (version >= 23)
                Write(@"war3mapImported\LoadingScreen.mdx");
            Write("TRIGSTR_099");
            Write("Island crossing");
            Write("TRIGSTR_001");
            fixture.Add("war3map.w3i", info);
            fixture.Add(
                "war3map.wts",
                "STRING 1\n{\nFixture team\n}\nSTRING 2\n{\nFirst line\nSecond line\n}\n"u8.ToArray(),
                locale: 0x40c
            );
            fixture.Add("FullScreen.tga", [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0, 3, 4, 5]);
            var bytes = fixture.Build();
            using var preview = new MemoryStream(bytes);
            using var loading = new MemoryStream(bytes);
            var details = MpqArchive.ReadMapDetails(loading, 0x40c, true);
            check(
                details.Info
                    is {
                        Author: "Fixture team",
                        Description: "First line\nSecond line",
                        Players: "2–6",
                        Width: 96,
                        Height: 128,
                        LoadingTitle: "Island crossing",
                        LoadingSubtitle: "Fixture team",
                        LoadingText: ""
                    }
                    && details.Info.LoadingPath == (version >= 23 ? @"war3mapImported\LoadingScreen.mdx" : "")
                    && details.Image is { Width: 1, Height: 1 } art
                    && art.Bgra.SequenceEqual(new byte[] { 3, 4, 5, 255 })
                    && MpqArchive.ReadMapDetails(preview, 0x40c, false).Image == null,
                $"W3I v{version} reads localized multiline text and loading art independently from the minimap"
            );
        }

        foreach (string format in new[] { "DXT1", "DXT3", "DXT5" })
        {
            int stride = format == "DXT1" ? 8 : 16;
            byte[] dds = new byte[128 + stride * 2];
            "DDS "u8.CopyTo(dds);
            foreach (var (offset, value) in new[] { (4, 124), (12, 3), (16, 5), (76, 32), (80, 4) })
                MpqFixtureWriter.Set(dds, offset, (uint)value);
            Encoding.ASCII.GetBytes(format).CopyTo(dds, 84);
            dds[128 + stride - 7] = 0xf8;
            dds[128 + stride - 4] = 0xe4;
            dds[^8] = 31;
            byte[]? Pixels(byte[] payload)
            {
                var model = new MpqFixtureWriter();
                model.Add("Fullscreen.dds", payload);
                using var sample = new MemoryStream(model.Build());
                return MpqArchive.ReadMapDetails(sample, 0, true).Image?.Bgra;
            }
            check(
                Pixels(dds) is { Length: 60 } rgba
                    && rgba[2] == 255
                    && rgba[6] == 0
                    && rgba[10] == 170
                    && rgba[14] == 85
                    && rgba[16] == 255
                    && rgba[56] == 255,
                $"{format} handles interpolation and partial blocks"
            );
            check(Pixels(dds[..^1]) == null, $"{format} rejects a truncated base level");
            MpqFixtureWriter.Set(dds, 16, 2049);
            check(Pixels(dds) == null, $"{format} obeys the loading artwork dimension limit");
        }

        var tiles = new MpqFixtureWriter();
        byte color = 0;
        foreach (string corner in new[] { "TL", "TR", "BL", "BR" })
        {
            int height = corner[0] == 'T' ? 512 : 256;
            byte[] tga = new byte[18 + 512 * height * 3];
            tga[2] = 2;
            tga[13] = 2;
            tga[15] = (byte)(height / 256);
            tga[16] = 24;
            tga[17] = 32;
            tga[18] = ++color;
            tiles.Add("LoadingScreen" + corner + ".tga", tga);
        }
        using var screen = new MemoryStream(tiles.Build());
        check(
            MpqArchive.ReadMapDetails(screen, 0, true).Image is { Width: 1024, Height: 768 } joined
                && joined.Bgra[0] == 1
                && joined.Bgra[512 * 4] == 2
                && joined.Bgra[512 * 4096] == 3
                && joined.Bgra[512 * 4096 + 512 * 4] == 4,
            "loading screen quadrants join at their original dimensions"
        );

        var previewOnly = new MpqFixtureWriter();
        previewOnly.Add("war3mapPreview.tga", [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0, 3, 4, 5]);
        using var map = new MemoryStream(previewOnly.Build());
        check(
            MpqArchive.ReadMapDetails(map, 0, false).Image != null
                && MpqArchive.ReadMapDetails(map, 0, true).Image == null,
            "missing loading art never substitutes the map preview"
        );
    }

    static void CheckIsolatedReader(Action<bool, string> check, string root)
    {
        // Optional, explicitly supplied release fixture. Do not enumerate a map directory.
        if (Environment.GetEnvironmentVariable("LOBBYWATCH_BETA5_FIXTURE") is { Length: > 0 } sample)
        {
            using var pinned = File.OpenRead(sample);
            string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pinned));
            if (hash != "e3f7594978dd347c13a40ad00a555ca83349296eeb7768ae57255d3ba97bc062")
                throw new InvalidDataException("Expected the reviewed Legion TD 11.5-beta5 fixture.");
            pinned.Position = 0;
            using var sandbox = new MapReaderSession();
            var actual = sandbox.Details(pinned, 0, MapRead.Loading, default);
            check(
                actual.Image is { Width: 1672, Height: 941 } full && full.Bgra.Distinct().Take(32).Count() == 32,
                "restricted reader decodes the full Legion TD beta5 loading texture"
            );
            Console.WriteLine(
                $"Beta5 AppContainer: {actual.Reader.Elapsed.TotalMilliseconds:N1} ms, outside parsing {actual.Reader.Overhead.TotalMilliseconds:N1} ms."
            );
        }
        // One constant JPEG block per component, with BGRA samples 32, 96, 160 and 224.
        byte[] jpeg = Convert.FromBase64String(
            "/9j/2wBDAAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAj/wAAUCAAIAAgEABEAAREAAhEAAxEA/8QAMQAAAAAMAAAAAAAAAAAAAAAAAAECAwQFBgcICQoLEAEAAAAAAAAAAAAAAAAAAAAA/9oADgQAAAEAAgADAAA/AHPmfNAfA//Z"
        );
        byte[] blp = new byte[160 + jpeg.Length];
        "BLP1"u8.CopyTo(blp);
        foreach (int pos in new[] { 8, 12, 16 })
            MpqFixtureWriter.Set(blp, pos, 8);
        MpqFixtureWriter.Set(blp, 28, 160);
        MpqFixtureWriter.Set(blp, 92, (uint)jpeg.Length);
        jpeg.CopyTo(blp, 160);
        var fixture = new MpqFixtureWriter();
        var info = MapInfo(31, "Island");
        "Team\0Across the bridge\0"u8.CopyTo(info.AsSpan(35));
        fixture.Add("war3map.w3i", info);
        fixture.Add("war3mapMap.blp", blp);
        fixture.Add("FullScreen.tga", [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0, 3, 4, 5]);
        var bytes = fixture.Build();
        string path = Path.Combine(root, "art.w3x");
        File.WriteAllBytes(path, bytes);
        using var catalog = new Catalog(Path.Combine(root, "reader.sqlite"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (var session = new MapReaderSession())
        using (var file = File.OpenRead(path))
            check(
                session.Titles(file, 0, default).Title == "Island",
                "a restricted job returns a title from a duplicated read handle"
            );
        long startup = clock.ElapsedMilliseconds;
        var item = LocalMapInventory.Read(catalog, path, root);
        clock.Restart();
        var result = LocalMapInventory.ReadDetails(item, root, false);
        long preview = clock.ElapsedMilliseconds;
        check(
            result?.Info is { Author: "Team", Description: "Across the bridge" }
                && result.Image is { Width: 8, Height: 8, Bgra: { Length: 256 } decoded }
                && Enumerable
                    .Range(0, 64)
                    .All(i => decoded.AsSpan(i * 4, 4).SequenceEqual(new byte[] { 32, 96, 160, 224 })),
            "isolated four-component minimap JPEG preserves each color and alpha channel through the Windows decoder"
        );
        check(
            LocalMapInventory.ReadPreview(item, root)?.Bgra.SequenceEqual(result!.Image!.Bgra) == true,
            "the standalone minimap reader uses the same isolated decoder"
        );
        check(
            LocalMapInventory.ReadDetails(item, root, true)?.Image is { Width: 1, Height: 1 } loading
                && loading.Bgra.SequenceEqual(new byte[] { 3, 4, 5, 255 }),
            "isolated loading image returns only BGRA pixels"
        );
        foreach (bool screen in new[] { false, true })
            check(
                LocalMapInventory.ReadDetails(item, root, screen, includeImage: false)
                    is { Info.Author: "Team", Image: null },
                "manual artwork returns text alone even when the requested image is available"
            );

        using (var file = File.OpenRead(path))
        using (var blocked = new MapReaderSession { Deadline = TimeSpan.Zero })
        {
            try
            {
                blocked.Titles(file, 0, default);
                check(false, "an expired reader returned a title");
            }
            catch (IOException e)
            {
                check(e.Message.Contains("timed out"), "a hard deadline stops the worker and rejects its result");
            }
        }
        string invalid = Path.Combine(root, "invalid.w3x");
        File.WriteAllBytes(invalid, new byte[512]);
        using (var session = new MapReaderSession())
        {
            using var wrong = File.OpenRead(invalid);
            try
            {
                session.Titles(wrong, 0, default, download: true);
                check(false, "accepted invalid download");
            }
            catch (IOException)
            {
                check(true, "worker exit rejects the download without a local parsing fallback");
            }
            using var file = File.OpenRead(path);
            check(
                session.Titles(file, 0, default).Title == "Island" && session.Starts == 2,
                "a failed request cannot contaminate the next worker"
            );
        }

        void Reject(Action<BinaryWriter> write, MapRead kind, string message)
        {
            using var buffer = new MemoryStream();
            using var output = new BinaryWriter(buffer);
            write(output);
            buffer.Position = 0;
            using var input = new BinaryReader(buffer);
            try
            {
                if (kind == MapRead.Title)
                    MapReaderProtocol.ReadTitle(input);
                else
                    MapReaderProtocol.ReadDetails(input, kind);
                check(false, message);
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            {
                check(true, message);
            }
        }
        Reject(
            w => w.Write7BitEncodedInt(int.MaxValue),
            MapRead.Title,
            "reject oversized response before allocating a string"
        );
        Reject(
            w =>
            {
                w.Write("Island");
                w.Write("Verified");
                w.Write("");
            },
            MapRead.Title,
            "worker cannot supply a verdict as a title source"
        );
        Reject(
            w =>
            {
                w.Write(false);
                w.Write(true);
                w.Write(513);
                w.Write(1);
            },
            MapRead.Details,
            "reject oversized minimap dimensions"
        );
        Reject(
            w =>
            {
                w.Write(false);
                w.Write(true);
                w.Write(1);
                w.Write(1);
                w.Write(4);
                w.Write(1);
            },
            MapRead.About,
            "text-only requests cannot carry pixels"
        );
        Reject(
            w =>
            {
                w.Write(false);
                w.Write(true);
                w.Write(1);
                w.Write(1);
                w.Write(9);
            },
            MapRead.Loading,
            "reject mismatched pixel counts"
        );
        Reject(
            w =>
            {
                w.Write(false);
                w.Write(true);
                w.Write(1);
                w.Write(1);
                w.Write(4);
            },
            MapRead.Loading,
            "reject truncated pixels"
        );

        var paths = Enumerable
            .Range(0, MapReaderProtocol.BatchSize + 1)
            .Select(i => Path.Combine(root, $"test{i}.w3x"))
            .ToArray();
        foreach (string name in paths)
            File.WriteAllBytes(name, bytes);
        long cold,
            cached;
        using (var batch = new LocalMapBatch(catalog))
        {
            clock.Restart();
            bool ok = paths.All(p => batch.Read(p, root).Title == "Island");
            batch.Flush();
            cold = clock.ElapsedMilliseconds;
            check(
                ok
                    && batch.ReaderStarts == 2
                    && batch.Stats is { Reads: 65, Cached: 0, Failed: 0 } stats
                    && stats.Elapsed >= stats.Parsing
                    && stats.Parsing > TimeSpan.Zero
                    && stats.Overhead > TimeSpan.Zero,
                "65 uncached maps measure reader time and reuse one title worker per 64 files"
            );
        }
        using (var probe = new LocalMapBatch(catalog, rereadTitles: true))
            check(
                probe.Read(paths[0], root) == catalog.InventoryAt(paths[0])
                    && probe.Stats is { Reads: 1, Cached: 0, Failed: 0 },
                "the one-time reader measurement bypasses an already indexed title without dropping the saved record"
            );
        using (var batch = new LocalMapBatch(catalog))
        {
            clock.Restart();
            bool ok = paths.All(p => batch.Read(p, root).Title == "Island");
            cached = clock.ElapsedMilliseconds;
            check(
                ok && batch.ReaderStarts == 0 && batch.Stats is { Cached: 65, Reads: 0, Elapsed.Ticks: 0 },
                "unchanged folder refreshes report cache hits and start no title workers"
            );
        }
        Console.WriteLine(
            $"Isolated reader fixture: first title {startup} ms, JPEG details {preview} ms, {paths.Length} titles {cold} ms, cached {cached} ms."
        );
    }

    internal static void Run(Action<bool, string> check)
    {
        CheckSelectedMap(check);
        const string decorated = "|cffABCDEFÉpreuve|r";
        const string stale = "Legion TD 10.1c TeamOZE W3C";
        check(
            Title(Header(decorated)) == (decorated, "Map header"),
            "folder list reads the header without opening an archive"
        );
        using (var map = new MemoryStream([.. Header(decorated), .. new byte[4096]]))
            check(
                MpqArchive.ReadMapTitle(map, 0).Title == decorated && map.Position == 4096,
                "a map with no archive falls back to the header after a bounded 4 KiB search"
            );
        check(
            Title([.. Header(stale), .. new byte[3584], .. Archive("Outside budget")]) == (stale, "Map header"),
            "metadata skips archives starting outside the bounded header search"
        );
        check(
            Titles([.. Header(stale), .. Archive("Correct title")]) == ("Correct title", "Map info", stale),
            "a literal map info name takes precedence over a reused header and unrelated strings"
        );
        check(
            LocalMapInventory.TitleKey("Legion TD |cffFFcc00 11.2c TeamOZE|r")
                == LocalMapInventory.TitleKey("Legion TD 11.2c TeamOZE"),
            "spaces around a color code do not split otherwise identical map names in the index"
        );
        byte[] invalid = new byte[512];
        "MPQ\x1A"u8.CopyTo(invalid);
        MpqFixtureWriter.Set(invalid, 4, 32);
        MpqFixtureWriter.Set(invalid, 16, 0x7fff_ffff);
        check(
            Titles([.. Header(stale), .. invalid, .. Archive("TRIGSTR_001")], 0x40c)
                == ("Nom français", "Map strings", stale),
            "a localized W3I name wins even with an unusable MPQ at 512 and the archive at 1024"
        );
        check(
            Titles([.. Header("TRIGSTR_001"), .. Archive("Current")], 0x40c) == ("Current", "Map info", "Nom français")
                && Title([.. Header("TRIGSTR_001"), .. Archive("TRIGSTR_999")]) == ("Default title", "Map strings")
                && Title([.. Header("TRIGSTR_999"), .. Archive("TRIGSTR_999")]) == ("", ""),
            "header references resolve independently and missing entries never appear as names"
        );
        check(
            Title([.. Header(stale), .. Archive("TRIGSTR_999")]) == (stale, "Map header")
                && Title([.. Header(stale), .. Archive("Unsupported", 99)]) == (stale, "Map header")
                && Title([.. Header(stale), .. Archive("unsafe\u202Etext")]) == (stale, "Map header"),
            "missing, unsupported and unsafe map info titles preserve a usable header"
        );
        check(
            Title(Archive("Ancient", 15)) == ("Ancient", "Map info")
                && Title(Archive("Classic", 25)).Title == "Classic",
            "raw MPQ map names respect old W3I layouts and bounded zlib decompression"
        );
        byte[] localized = Archive("TRIGSTR_001");
        foreach (int slots in new[] { 32_768, 65_536, 131_072 })
            check(
                Title(Archive("TRIGSTR_001", 39, slots), 0x40c) == ("Nom français", "Map strings"),
                $"localized title resolves through a {slots:N0}-slot MPQ hash table"
            );
        check(
            Title(Archive("TRIGSTR_001", 39, 131_073)).Title == "",
            "metadata still enforces its hash table budget on a complete archive"
        );
        check(
            Title(Archive("TRIGSTR_001", 39)) == ("Default title", "Map strings"),
            "Warcraft III 3.0 W3I v39 points to the in-game title after the build fields"
        );
        check(
            Title(localized, 0x40c) == ("Nom français", "Map strings")
                && Title(localized, 0x409).Title == "Default title",
            "Reforged W3I trigger string resolves the preferred MPQ locale then the neutral entry"
        );
        check(
            Title(Archive("TRIGSTR_999")).Title == "" && Title(Archive("invented layout", 99)).Title == "",
            "missing trigger string and unknown W3I format leave title unavailable"
        );
        var largeStrings = StringTableArchive("STRING 1\r\n{\r\nTower fixture\r\n}\r\n" + new string(' ', 600_000));
        check(
            Title(largeStrings) == ("Tower fixture", "Map strings"),
            "a small title near the beginning of a large WTS is read by reference"
        );
        var laterTitle = StringTableArchive(new string(' ', 600_000) + "\nSTRING 1\n{\nLate title\n}\n");
        check(Title(laterTitle).Title == "Late title", "the title lookup also reaches entries beyond its first prefix");
        const string firstLines = "\nSTRING 1\n{\nFirst line\n}";
        string splitLine = firstLines.PadLeft(16 * 1024) + " continued\n}";
        check(
            Title(StringTableArchive(splitLine)).Title == "First line } continued",
            "a brace at the end of the prefix is part of the title when its line continues"
        );
        string longest = new('a', 256);
        check(
            Title(StringTableArchive($"STRING 1\n{{\n{longest}\n}}")).Title == longest
                && Title(StringTableArchive($"STRING 1\n{{\n{longest}a\n}}")).Title == "",
            "a single-line WTS title accepts exactly the same 256 characters as a direct title"
        );
        byte[] malformed = Header("X");
        Array.Fill(malformed, (byte)'x', 8, 504);
        check(
            Title(malformed).Title == "" && Title(Header("name\u202Eevil")).Title == "",
            "unterminated or unsafe display names stay unavailable"
        );
        var oversized = new MpqFixtureWriter { ChangeHeader = header => MpqFixtureWriter.Set(header, 24, 0x7fff_ffff) };
        oversized.Add("war3map.w3i", MapInfo(25, "Bad header"));
        check(Title(oversized.Build()).Title == "", "metadata rejects oversized MPQ tables before traversal");
        var member = new MpqFixtureWriter
        {
            ChangeBlockTable = blocks => MpqFixtureWriter.Set(blocks, 8, 512 * 1024 + 1),
        };
        member.Add("war3map.w3i", MapInfo(25, "Oversized"), MpqFileFlags.Compressed);
        check(Title(member.Build()).Title == "", "metadata rejects an over-budget expanded member");
        check(
            Title(localized[..(localized.Length / 2)]).Title == "",
            "truncated archive leaves an ordinary unnamed row"
        );
        check(
            Title([.. Header(stale), .. member.Build()]) == (stale, "Map header")
                && Title([.. Header(stale), .. localized[..(localized.Length / 2)]]) == (stale, "Map header"),
            "oversized map info and a truncated archive fall back to the readable header"
        );

        byte[] tga = new byte[22];
        tga[2] = 10;
        tga[12] = 2;
        tga[14] = 1;
        tga[16] = 24;
        tga[18] = 0x81;
        tga[19] = 12;
        tga[20] = 34;
        tga[21] = 56;
        (int Width, int Height, byte[] Bgra)? Preview(byte[] bytes)
        {
            var fixture = new MpqFixtureWriter();
            fixture.Add("war3mapMap.tga", bytes);
            using var stream = new MemoryStream(fixture.Build());
            return MpqArchive.ReadMapPreview(stream, 0);
        }
        var preview = Preview(tga);
        check(
            preview is { Width: 2, Height: 1 }
                && preview.Value.Bgra.SequenceEqual(new byte[] { 12, 34, 56, 255, 12, 34, 56, 255 }),
            "selected minimap decodes bounded TGA packets into opaque BGRA"
        );
        tga[18] = 0xff;
        check(Preview(tga) == null, "minimap rejects a packet that overflows the image dimensions");
        tga[13] = 8;
        check(Preview(tga) == null, "minimap rejects oversized dimensions before allocation");
        byte[] raw = new byte[24];
        raw[2] = 2;
        raw[12] = 1;
        raw[14] = 2;
        raw[16] = 24;
        raw[18] = 1;
        raw[21] = 2;
        check(
            Preview(raw) is { } oriented && oriented.Bgra[0] == 2 && oriented.Bgra[4] == 1,
            "stored bottom-up true-color preview is returned top-down"
        );
        var blpMap = new MpqFixtureWriter();
        byte[] indexed = new byte[1184];
        "BLP1"u8.CopyTo(indexed);
        foreach (int offset in new[] { 4, 16 })
            MpqFixtureWriter.Set(indexed, offset, 1);
        MpqFixtureWriter.Set(indexed, 12, 2);
        MpqFixtureWriter.Set(indexed, 28, 1180);
        MpqFixtureWriter.Set(indexed, 92, 2);
        indexed[160] = 42;
        indexed[162] = 88;
        indexed[1180] = 1;
        blpMap.Add("war3mapMap.blp", indexed);
        using (var stream = new MemoryStream(blpMap.Build()))
            check(
                MpqArchive.ReadMapPreview(stream, 0) is { Width: 2, Height: 1 } paletted
                    && paletted.Bgra.SequenceEqual(new byte[] { 42, 0, 88, 255, 0, 0, 0, 255 }),
                "selected minimap reads a BLP1 color palette in file channel order"
            );
        byte[] jpeg = Convert.FromHexString(
            "FFD8FFC00014080001000204001100011100021100031100FFDA000E040000010002000300003F00FFD9"
        );
        byte[] blp = new byte[160 + jpeg.Length];
        "BLP1"u8.CopyTo(blp);
        MpqFixtureWriter.Set(blp, 12, 2);
        MpqFixtureWriter.Set(blp, 16, 1);
        MpqFixtureWriter.Set(blp, 156, 5);
        MpqFixtureWriter.Set(blp, 28, 165);
        MpqFixtureWriter.Set(blp, 92, (uint)jpeg.Length - 5);
        jpeg.CopyTo(blp, 160);
        var blpJpeg = new MpqFixtureWriter();
        blpJpeg.Add("war3mapPreview.blp", blp);
        blpJpeg.Add("war3mapMap.tga", raw);
        using (var stream = new MemoryStream(blpJpeg.Build()))
        {
            check(
                MpqArchive.ReadMapPreview(stream, 0, default, (data, w, h) =>
                    data.SequenceEqual(jpeg) && w == 2 && h == 1 ? new byte[] { 1, 2, 3, 0, 4, 5, 6, 0 } : null
                )
                    is { } image
                    && image.Bgra[3] == 255
                    && image.Bgra[4] == 4,
                "custom BLP preview rejoins its shared JPEG header, restores opaque alpha and precedes the minimap"
            );
            check(
                MpqArchive.ReadMapPreview(stream, 0, default, (_, _, _) => null) is { Height: 2 },
                "an unreadable custom preview falls back to the map's minimap"
            );
        }
        blp[167] = 0xff; // Declared JPEG frame height now disagrees with the tiny BLP.
        var malformedPreview = new MpqFixtureWriter();
        malformedPreview.Add("war3mapMap.blp", blp);
        using (var stream = new MemoryStream(malformedPreview.Build()))
            check(
                MpqArchive.ReadMapPreview(stream, 0, default, (_, _, _) => throw new Exception("Unexpected codec call"))
                    == null,
                "a malformed BLP never passes conflicting JPEG dimensions to the decoder"
            );

        string root = Path.Combine(Path.GetTempPath(), $"LobbyWatchTitleTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string database = Path.Combine(root, "inventory.sqlite"),
                a = Path.Combine(root, "First~1.w3x");
            CheckIsolatedReader(check, Directory.CreateDirectory(Path.Combine(root, "reader")).FullName);
            string b = Path.Combine(root, "unrelated.w3x"),
                c = Path.Combine(root, "First.w3x");
            File.WriteAllBytes(a, [.. Header(stale), .. invalid, .. Archive(decorated, 39, 65_536)]);
            File.WriteAllBytes(b, [.. Header(decorated), .. Archive("Épreuve")]);
            File.WriteAllBytes(c, Header("Different"));
            LocalMapMetadata old;
            using (var catalog = new Catalog(database))
            {
                old = LocalMapInventory.Read(catalog, a, root);
                var same = LocalMapInventory.Read(catalog, b, root);
                check(
                    old is { Title: decorated, HeaderTitle: stale, Source: "Map info" } && same.HeaderTitle == null,
                    "inventory keeps a distinct header for display and ignores color-only differences"
                );
                LocalMapInventory.Read(catalog, c, root);
                var dirty = catalog.InventoryRevision;
                LocalMapInventory.Read(catalog, a, root);
                var matches = catalog.LocalNamesakes("First.w3x", "e\u0301preuve");
                check(
                    matches.Count == 3
                        && matches.All(m => m.Fingerprint == null)
                        && matches.Single(m => m.Path == a) is { SameFileName: true, SameMapTitle: true }
                        && matches.Single(m => m.Path == b) is { SameFileName: false, SameMapTitle: true }
                        && matches.Single(m => m.Path == c) is { SameFileName: true, SameMapTitle: false },
                    "unhashed namesakes independently match the displayed map title and released filename"
                );
                check(
                    catalog.InventoryRevision == dirty && catalog.Revision == 0 && catalog.Entries().Count == 0,
                    "refreshing unchanged titles leaves identity and inventory revisions alone"
                );
                var legacy = old with { Title = "", Source = "", ReaderVersion = 4, HeaderTitle = null };
                catalog.RecordInventory([new(old, legacy, null)]);
                check(
                    catalog.InventoryAt(a) == legacy
                        && LocalMapInventory.Read(catalog, a, root) == old
                        && old.ReaderVersion > legacy.ReaderVersion
                        && catalog.InventoryAt(a) == old,
                    "cached missing names from the older reader are recovered without changing the map"
                );
                var fingerprint = Fingerprints.Hash(a).GetAwaiter().GetResult();
                catalog.RecordFingerprint(fingerprint);
                long revision = catalog.Revision;
                var prior = old with { Title = stale, Source = "Map header", ReaderVersion = 5, HeaderTitle = null };
                catalog.RecordInventory([new(old, prior, null)]);
                check(
                    catalog.InventoryAt(a) == prior
                        && !LocalMapInventory.IsCurrent(prior, root)
                        && !Json.Write(prior).Contains("header_title")
                        && LocalMapInventory.Read(catalog, a, root) == old
                        && catalog.InventoryAt(a) == old
                        && catalog.Revision == revision
                        && catalog.Location(a) == fingerprint
                        && !catalog.LocalNamesakes("irrelevant.w3x", stale).Any(m => m.Path == a),
                    "upgrading a header-first cache reindexes the corrected title without invalidating the fingerprint"
                );
                var snapshot = new OfficialSnapshot(DateTime.UtcNow, []);
                var report = MapIdentityReport.ForFile(catalog, root, fingerprint, snapshot);
                check(
                    report.MapName == "Épreuve"
                        && !MapFlagText.Fraud(report.Flags)
                        && MapFlagText.Fraud(
                            MapIdentityReport
                                .OfficialName(
                                    catalog,
                                    snapshot,
                                    DateTime.UtcNow,
                                    "First~1.w3x",
                                    fingerprint.Sha1,
                                    [fingerprint.Sha256],
                                    "This file",
                                    stale
                                )
                                .Flag
                        ),
                    "a stale supported-series header is excluded from the publisher check when map info is usable"
                );
                check(
                    catalog.LocalNamesakes("irrelevant.w3x", "Épreuve").Single(m => m.Path == a).Fingerprint != null,
                    "renamed local title matches join a fingerprint only for the same file stamp"
                );
            }
            using (var catalog = new Catalog(database))
            {
                check(
                    catalog.InventoryForFolder(root).Count == 3 && catalog.InventoryAt(a) == old,
                    "unhashed map titles survive reopening alongside their separately verified locations"
                );
                File.Delete(a);
                File.WriteAllBytes(a, Header("Changed"));
                var replaced = MapIdentityReport.Resolve(
                    catalog,
                    root,
                    Path.GetFileName(a),
                    new string('f', 40),
                    mapName: "Épreuve"
                );
                check(
                    replaced.SameName.Single(f => f.Path == a)
                        is { Sha256.Length: 0, SameMapTitle: false, SameFileName: true }
                        && replaced.ConflictingFile?.Path != a,
                    "a replaced namesake carries no obsolete title, digest or collision claim before a folder refresh"
                );
                check(
                    !LocalMapInventory.IsCurrent(old, root)
                        && LocalMapInventory.ReadPreview(old, root) == null
                        && LocalMapInventory.ReadDetails(old, root, true) == null,
                    "replacement at the same path invalidates the cached title and selected preview"
                );
                var fresh = LocalMapInventory.Read(catalog, a, root);
                catalog.ForgetInventory(old);
                check(
                    catalog.InventoryAt(a) == fresh && catalog.Location(a) == null,
                    "refresh removes a stale fingerprint and delayed cleanup preserves a newer title"
                );
                string child = Directory.CreateDirectory(Path.Combine(root, "Folder")).FullName;
                string nested = Path.Combine(child, "nested.w3x");
                File.WriteAllBytes(nested, Header("First read"));
                long revision = catalog.InventoryRevision;
                var canceled = new CancellationToken(true);
                try
                {
                    LocalMapInventory.Read(catalog, nested, root, canceled);
                    check(false, "canceled title read returned");
                }
                catch (OperationCanceledException error)
                {
                    check(
                        error.CancellationToken == canceled
                            && catalog.InventoryAt(nested) == null
                            && catalog.InventoryRevision == revision,
                        "canceled title read leaves the inventory intact"
                    );
                }
                using var pending = new LocalMapBatch(catalog);
                pending.Read(nested, root);
                check(
                    catalog.InventoryAt(nested) == null,
                    "folder worker defers individual writes until publishing a batch"
                );
                File.WriteAllBytes(nested, Header("Latest read"));
                var latest = LocalMapInventory.Read(catalog, nested, root);
                pending.Flush();
                check(catalog.InventoryAt(nested) == latest, "a delayed folder write cannot replace a newer title");
                check(
                    catalog.InventoryPages(root, false, default).Count() == 3
                        && catalog.InventoryPages(root, true, default).Count() == 4
                        && catalog.InventoryForFolder(child).Single() == latest,
                    "paged folder inventory distinguishes direct files from subfolders"
                );
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
