using System.Buffers.Binary;
using System.Text;
using Wc3.SimpleApi;

internal static partial class SelectionTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok)
                throw new Exception(name);
            checks++;
            Console.WriteLine("PASS " + name);
        }
        var now = DateTimeOffset.UtcNow;
        var row = new GameListing(7, "Lobby", "Map", "Maps/Download/map.w3x", "Host", 1, 8, 30, now, now, "session", 1);
        var observation = new SelectionObservation(7, row.Name, row.MapFile, row.Host, now);
        var bound = SelectionBinding.Bind(observation, [row], [row], now);
        Check(bound?.Listing == row, "selection binds without touching a local map file");
        Check(
            SelectionBinding.Bind(observation, [row], [], now) == null,
            "removed listing rejects retained frontend selection"
        );
        Check(
            SelectionBinding.Bind(observation, [row], [row with { Generation = 2 }], now) == null,
            "ID recycling during a read rejects old selection"
        );
        Check(
            SelectionBinding.Bind(observation, [row], [row with { ConnectionId = "new" }], now) == null,
            "reconnect invalidates read across connections"
        );
        Check(SelectionBinding.Bind(observation, [row, row], [row], now) == null, "duplicate ID is ambiguous");
        Check(
            SelectionBinding.Bind(observation with { Host = "Different" }, [row], [row], now) == null,
            "host mismatch is not a selected listing"
        );
        Check(
            SelectionBinding.Bind(observation with { MapFile = "Maps/other.w3x" }, [row], [row], now) == null,
            "same ID with another map is rejected"
        );
        Check(
            SelectionBinding.Bind(observation with { ObservedUtc = now.AddSeconds(1) }, [row], [row], now) == null,
            "future timestamps cannot confer freshness"
        );
        Check(SelectionBinding.Current(bound, [row], now.AddSeconds(3)) == null, "selection ages out without refresh");
        Check(
            SelectionBinding.Current(bound, [row with { LastSeenUtc = now.AddSeconds(-31) }], now) == null,
            "old list expires even with recent selection"
        );
        var heuristic = new ListingAssociation(row, AssociationStatus.Candidate, new string('a', 40), "heuristic", now);
        Check(
            SelectionBinding.Advertisement(bound, [heuristic], now) == null,
            "heuristic path association cannot supply selected advertised verdict"
        );
        using (var reader = new CefSelectedListingReader(new(9999, 0, "fixture", "fixture")))
        {
            Check(
                reader.Read(new(false, [row]), default).Observation == null && reader.AttemptedBytes == 0,
                "inactive request performs no process or memory access"
            );
            Check(
                reader.Read(new(true, []), default).Observation == null && reader.AttemptedBytes == 0,
                "empty list performs no process or memory access"
            );
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try
            {
                reader.Read(new(false, []), cancel.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(true, "cancelled selection request exits immediately");
            }
        }
        var f = new Fixture();
        var read = f.Read();
        Check(
            read is { ListingId: 84, Name: "Fixture lobby", Host: "fixture-host" }
                && read.MapFile == "Maps/Download/missing.w3x",
            "complete synthetic TLS/V8/DOM chain resolves selection"
        );
        Check(f.Requested < 65536 && f.Largest <= 4096, "full rooted walk stays inside byte and per-read bounds");
        var renderer = Warcraft24371Layouts.Instance.Renderer;
        var wrongDescriptor = renderer with
        {
            Context = renderer.Context with { DescriptorRva = renderer.Context.DescriptorRva + 8 },
        };
        Reject(
            () => f.Read(wrongDescriptor),
            "renderer rejects a mismatched descriptor on the same fixture bytes",
            Check
        );
        f = new();
        f.Put32(f.StateAddress + 12, unchecked((uint)-2));
        Check(f.Read() == null, "cleared selection -1 yields no evidence");
        f = new();
        f.Put32(f.StateAddress + 12, 166);
        Reject(() => f.Read(), "ID/object mismatch", Check);
        f = new();
        f.Put64(f.Module + 0x70d0aa0, 0x111111);
        Reject(() => f.Read(), "wrong CEF singleton", Check);
        f = new();
        f.Put32(f.Module + 0x7048534, 99999);
        Reject(() => f.Read(), "out-of-range TLS index", Check);
        f = new();
        f.Put64(f.ScreenNode + 24, 0x555555);
        Reject(() => f.Read(), "detached DOM child", Check);
        f = new();
        f.ChangeAfterStateRead = true;
        Reject(() => f.Read(), "state changed during snapshot", Check);
        f = new();
        f.AfterRead = (address, size) =>
        {
            if (address == f.StateAddress && size == 24)
                f.Put32(0x500000 + 34 * 16 + 8, 99);
        };
        Reject(() => f.Read(), "TLS entry generation changes invalidate the snapshot", Check);
        f = new();
        f.AfterRead = (address, size) =>
        {
            if (address == f.StateAddress && size == 24)
                f.Put64(f.ScreenNode + 24, 0x555555);
        };
        Reject(() => f.Read(), "DOM detachment during state read invalidates selection", Check);
        f = new();
        f.AfterRead = (address, size) =>
        {
            if (address == f.SelectedObjectAddress && size == 28)
                f.Put32(f.SelectedObjectAddress + 12, 166);
        };
        Reject(() => f.Read(), "in-place selected object mutation invalidates selection", Check);
        f = new(createGame: true);
        Check(
            f.ReadLocal() == new SelectedLocalMap("D:/Fixture/Maps/", "Fixture.w3x", 1, 2),
            "Create Game resolves only the selected slot of the displayed array"
        );
        Check(f.Requested < 65536 && f.Largest <= 4096, "Create Game uses the existing selection budget");
        Check(new Fixture(createGame: true, index: -1).ReadLocal() == null, "no selected map yields no file");
        Reject(() => new Fixture(createGame: true, folder: true).ReadLocal(), "selected folder", Check);
        Reject(() => new Fixture(createGame: true, index: 2).ReadLocal(), "selected index past end", Check);
        Reject(
            () => new Fixture(createGame: true, name: new string('x', 513)).ReadLocal(),
            "overlong selected name",
            Check
        );
        f = new(createGame: true);
        f.AfterRead = (address, size) =>
        {
            if (address == f.StateAddress && size == 32)
                f.Put32(address + 12, f.OtherMaps);
        };
        Reject(() => f.ReadLocal(), "maps replaced during read with another valid array", Check);
        f = new(createGame: true);
        f.AfterRead = (address, size) =>
        {
            if (address == f.StateAddress && size == 32)
                f.Put32(address + 16, 0);
        };
        Reject(() => f.ReadLocal(), "selected index changed during read", Check);
        f = new(createGame: true);
        f.Put32(f.ArrayAddress + 12, 4097 * 2);
        Reject(() => f.ReadLocal(), "listed array exceeds 4096", Check);
        f = new(createGame: true);
        f.Put32(f.ElementsAddress + 4, 2);
        Reject(() => f.ReadLocal(), "short backing store", Check);
        var budget = new CefBudget((_, size) => new byte[size], default, 16);
        budget.Read(0x10000, 16);
        Reject(() => budget.Read(0x10000, 1), "aggregate byte limit", Check);
        Reject(() => new CefBudget((_, size) => new byte[size], default).Read(0x10000, 4097), "per-read limit", Check);
        Check(CefV8.Smi(0xfffffffe) == -1, "compressed Smi decoding preserves signed clear ID");
        f = new();
        var v = new CefV8(new(f.ReadMemory, default), Fixture.Cage, f.Module, Warcraft24371Layouts.Instance.Renderer);
        Reject(() => v.Data(3, 4), "weak pointer rejected", Check);
        var external = f.External("__DEBUG");
        Check(v.String(external) == "__DEBUG", "uncached Blink string decoded without invoking virtual code");
        try
        {
            new Fixture(joinedRoom: true).ReadRows();
            throw new Exception("A joined room was still treated as the Custom Games list");
        }
        catch (CefSelectionMissing missing)
        {
            Check(missing.ScreenMissing, "a mounted joined room has no Custom Games owner");
        }
        try
        {
            CefV8.Required([], "gameId");
            throw new Exception("A missing row property was accepted");
        }
        catch (CefSelectionMissing missing)
        {
            Check(!missing.ScreenMissing, "a changing row does not mean the list closed");
        }
        var hover = new Fixture(browserRows: true);
        hover.ChangeHoveredRow(7);
        Check(
            hover.ReadRows() is { SelectedId: 7, Rows: [{ Id: 7, Name: "Fixture row" }] },
            "hover can replace row props and selection without invalidating identical visible rows"
        );
        var recycled = new Fixture(browserRows: true);
        recycled.ChangeHoveredRow(11);
        Check(
            recycled.ReadRows() is { Rows.Count: 0, RecycledRows: 1 },
            "a recycled row ID during hover produces no drawable verdict"
        );
        LobbyViewport? ScrollDuringRead(float pixels)
        {
            var scrolling = new Fixture(browserRows: true, browserRowCount: 8);
            scrolling.AfterRead = (at, size) =>
            {
                if (at != scrolling.ScrollAddress || size != 4)
                    return;
                scrolling.AfterRead = null;
                scrolling.Put32(at, BitConverter.SingleToUInt32Bits(pixels));
            };
            return scrolling.ReadRows();
        }
        Check(
            ScrollDuringRead(8) is { ScrollAdjusted: true, Rows.Count: 8 } moved && moved.Rows[0].CenterY == 104,
            "a fractional scroll uses the final position with both identity checks intact"
        );
        Check(
            ScrollDuringRead(44) is { Rows.Count: 7 } shiftedRows && shiftedRows.Rows[0] is { Id: 8, CenterY: 112 },
            "one row of scrolling clips the old leading icon and aligns the remaining rows"
        );
        Reject(() => ScrollDuringRead(88), "a larger scroll requires a fresh layout", Check);
        var duplicate = new Fixture(browserRows: true, browserRowCount: 2);
        duplicate.ChangeHoveredRow(8);
        Reject(() => duplicate.ReadRows(), "recycling into another visible listing ID is ambiguous", Check);
        var shifted = new Fixture(browserRows: true);
        shifted.ChangeHoveredRow(7, shiftColumn: true);
        Reject(() => shifted.ReadRows(), "moved column during hover", Check);
        var populated = new Fixture(browserRows: true, browserRowCount: 16);
        var allRows = populated.ReadRows();
        Check(allRows?.Rows.Count == 16, "a populated Custom Games list fits the viewport read budget");
        Check(allRows?.HostField == null, "a row-only request never reports the selected host");
        var pane = populated.ReadRows(host: true);
        Check(
            pane is { Rows.Count: 16, HostField.Selection.ListingId: 84, HostField.Selection.Host: "fixture-host" }
                && pane.HostField.Value == new System.Drawing.RectangleF(1646, 540, 147, 16),
            "the selected host is measured from the independent options pane within the populated viewport budget"
        );
        populated.Put32(populated.OptionsScroll, BitConverter.SingleToUInt32Bits(7));
        Check(
            populated.ReadRows(true)?.HostField?.Value.Top == 533,
            "independent right-hand scrolling follows the name"
        );
        populated.Put32(populated.OptionsScroll, BitConverter.SingleToUInt32Bits(11));
        Check(
            populated.ReadRows(true) is { Rows.Count: 16, HostField: null },
            "a clipped name hides only its own warning"
        );
        populated.Put32(populated.OptionsScroll, 0);
        populated.AfterRead = (at, size) =>
        {
            if (at != populated.HostFrame || size != 16)
                return;
            populated.AfterRead = null;
            populated.Put32(populated.OptionsScroll, BitConverter.SingleToUInt32Bits(2));
        };
        Check(
            populated.ReadRows(true) is { Rows.Count: 16, HostField: null },
            "scrolling between passes retires only the host field"
        );
        populated.ChangeHostValue();
        Check(
            populated.ReadRows(true) is { Rows.Count: 16, HostField: null },
            "a retained host from another selection is never marked"
        );
        populated.ChangeHoveredRow(101);
        var remaining = populated.ReadRows();
        Check(
            remaining != null && remaining.Rows.Select(row => row.Id).SequenceEqual(Enumerable.Range(8, 15)),
            "a listing replaced during a read must not suppress the other fifteen stable icons"
        );
        Check(
            populated.ReadRows() is { Rows.Count: 16 } recovered && recovered.Rows[0].Id == 101,
            "the replacement listing returns with its own ID on the next stable sample"
        );
        var room = new Fixture(joinedRoom: true);
        var fields = room.ReadRoom();
        Check(
            fields is { LobbyName: "Fixture room", Players.Count: 2 }
                && fields.HeaderSpace == new System.Drawing.RectangleF(60, 100, 640, 40)
                && fields.BesideGameName == new System.Drawing.RectangleF(654, 143, 46, 20)
                && fields.Players[0] is { Slot: 3, Name: "FixtureElm#2001", NameField.X: 200, NameField.Y: 260 }
                && fields.Players[1] is { Slot: 12, Name: "FixtureElm#2002", NameField.X: 840 },
            "room reader measures the header and both columns and skips empty and computer slots"
        );
        room.Put32(room.ScrollAddress, BitConverter.SingleToUInt32Bits(45));
        Check(room.ReadRoom()?.Players[0].NameField.Y == 215, "room fields follow the actual scroll offset");
        room.Put32(room.ScrollAddress, BitConverter.SingleToUInt32Bits(100));
        Check(
            room.ReadRoom() is { Players.Count: 0, ScrollY: 100 } clipped
                && clipped.PlayerBounds == new System.Drawing.RectangleF(70, 210, 1280, 400),
            "clipped room fields have no interactive target and even an empty view reports the scroll and bounds"
        );
        foreach (bool left in new[] { true, false })
        foreach (bool emptyMounted in new[] { true, false })
        {
            var sparse = new Fixture(joinedRoom: true);
            sparse.OnlyRoomSide(left, emptyMounted);
            var single = sparse.ReadRoom();
            Check(
                single is { Players.Count: 1 }
                    && single.Players[0].Slot == (left ? 3 : 12)
                    && single.Players[0].NameField.X == (left ? 200 : 840),
                $"one occupied team binds its field on first read (left={left}, empty column mounted={emptyMounted})"
            );
            sparse.RemoveRoomScrollArea();
            Check(
                sparse.ReadRoom()?.Players.Single() == single!.Players[0],
                "a room without overflow uses its unscrolled fields"
            );
        }
        var emptyTeam = new Fixture(joinedRoom: true);
        emptyTeam.EmptyLeftPlayer();
        Check(
            emptyTeam.ReadRoom() is { Players: [{ Slot: 12 }] },
            "an empty team with mounted slots needs no name button for the other team to appear"
        );
        var changing = new Fixture(joinedRoom: true);
        changing.ReplaceRoomPlayerDuringRead();
        Check(
            changing.ReadRoom() is { Players: [{ Slot: 12 }] },
            "a recycled player field preserves the other team's button"
        );
        Check(
            changing.ReadRoom() is { Players: [{ Slot: 3, Name: "FixturePine#2010" }, { Slot: 12 }] },
            "the replacement gets its own field on the next read"
        );
        var dictionary = f.DictionaryObject(4096);
        Reject(() => v.Properties(dictionary), "unbounded property dictionary rejected", Check);
        Console.WriteLine($"{checks} selection checks passed.");
    }

    static void Reject(Action action, string name, Action<bool, string> check)
    {
        try
        {
            action();
            throw new Exception("Accepted " + name);
        }
        catch (CefReadRejected)
        {
            check(true, name);
        }
        catch (CefSelectionMissing)
        {
            check(true, name);
        }
    }

    internal sealed partial class Fixture
    {
        public const ulong Cage = 0x20000000000;
        public readonly ulong Module = 0x7ffa00000000;
        readonly Dictionary<ulong, byte[]> regions = [];
        uint allocation = 0x100000;
        ulong native = 0x800000;
        readonly uint stringMap,
            undefined,
            emptyDescriptors;
        public ulong StateAddress,
            ScreenNode,
            SelectedObjectAddress;
        public Action<ulong, int>? AfterRead;
        public bool ChangeAfterStateRead;
        public long Requested;
        public int Largest;
        public uint OtherMaps;
        public ulong ArrayAddress,
            ElementsAddress;

        public Fixture(
            bool createGame = false,
            int index = 1,
            bool folder = false,
            string name = "Fixture.w3x",
            bool joinedRoom = false,
            bool browserRows = false,
            int browserRowCount = 1
        )
        {
            stringMap = Map(8);
            undefined = Raw(4);
            Put32(Pointer(undefined), Map(67));
            emptyDescriptors = Raw(16);
            uint selectedObject = Object(
                new()
                {
                    ["id"] = 168,
                    ["name"] = String("Fixture lobby"),
                    ["mapFile"] = String("Maps/Download/missing.w3x"),
                    ["mapProperties"] = Object(new() { ["playerHost"] = String("fixture-host") }),
                }
            );
            SelectedObjectAddress = Pointer(selectedObject);
            uint state = Object(
                new()
                {
                    ["selectedGameId"] = 168,
                    ["selectedGameObj"] = selectedObject,
                    ["selectedMapFile"] = String("Maps/Download/missing.w3x"),
                }
            );
            StateAddress = Pointer(state);
            uint component = Object(new() { ["state"] = state });
            if (createGame)
            {
                uint boolean = Raw(28);
                Put32(Pointer(boolean), Map(67));
                Put32(Pointer(boolean) + 24, folder ? 2u : 0u);
                uint item = Object(
                    new()
                    {
                        ["filename"] = String(name),
                        ["filepath"] = String("D:/Fixture/Maps/"),
                        ["isFolder"] = boolean,
                    }
                );
                uint elements = Raw(16);
                ElementsAddress = Pointer(elements);
                Put32(ElementsAddress, Map(116));
                Put32(ElementsAddress + 4, 4);
                // Slot zero is deliberately undecodable.
                Put32(ElementsAddress + 12, item);
                uint Array()
                {
                    uint array = Raw(16);
                    Put32(Pointer(array), Map(1059));
                    Put32(Pointer(array) + 8, elements);
                    Put32(Pointer(array) + 12, 4);
                    return array;
                }
                uint maps = Array();
                ArrayAddress = Pointer(maps);
                OtherMaps = Array();
                var props = Object(
                    new()
                    {
                        ["maps"] = maps,
                        ["selectedMap"] = unchecked((uint)(index * 2)),
                        ["currentDir"] = undefined,
                        ["prevDirStack"] = undefined,
                        ["updateSelectedMap"] = undefined,
                    }
                );
                StateAddress = Pointer(props);
                component = Object(new() { ["_component"] = Object(new() { ["props"] = props }) });
            }
            ulong doc = Node(0),
                parent = doc;
            foreach (int i in new[] { 1, 2, 1, 0 })
                parent = Children(parent, i + 1)[i];
            ScreenNode = Children(parent, 5)[4];
            if (joinedRoom)
            {
                state = Object(
                    new()
                    {
                        ["lobbyName"] = String("Fixture room"),
                        ["teamData"] = undefined,
                        ["players"] = undefined,
                        ["mapFlags"] = undefined,
                    }
                );
            }
            if (joinedRoom || browserRows)
                component = Object(new() { ["base"] = 0, ["state"] = state });
            uint wrapper = Wrapper(ScreenNode, Object(new() { ["_component"] = component }, 1056));
            if (joinedRoom || browserRows)
            {
                Put32(Pointer(component) + 12, wrapper);
                BuildViewport(browserRows, browserRowCount);
            }
            uint docWrapper = Wrapper(doc, Object([], 1056));
            uint symbol = Raw(16);
            Put32(Pointer(symbol), Map(64));
            Put32(Pointer(symbol) + 12, String("Window#DocumentCachedAccessor"));
            uint cell = Raw(16);
            Put32(Pointer(cell), Map(169));
            Put32(Pointer(cell) + 4, symbol);
            Put32(Pointer(cell) + 12, docWrapper);
            uint dict = Raw(44);
            Put32(Pointer(dict), Map(119));
            Put32(Pointer(dict) + 16, 8);
            for (int i = 0; i < 4; i++)
                Put32(Pointer(dict) + 28 + (ulong)i * 4, i == 1 ? cell : undefined);
            uint global = Raw(12);
            Put32(Pointer(global), Map(177));
            Put32(Pointer(global) + 4, dict);
            uint context = Raw(0x424);
            Put32(Pointer(context), Map(142));
            Put32(Pointer(context) + 4, 526);
            Put32(Pointer(context) + 16, global);
            Put32(Pointer(context) + 0x420, undefined);
            Add(Cage + 0x99d0, 8);
            Put64(Cage + 0x99d0, Cage | context);
            Add(Cage + 0xa0, 8);
            Put64(Cage + 0xa0, Cage | undefined);
            Add(Module + 0x70d0aa0, 16);
            Put64(Module + 0x70d0aa0, Module + 0x70d0aa8);
            Put32(Module + 0x70d0aa8, 34);
            Add(Module + 0x7048534, 4);
            Put32(Module + 0x7048534, 23);
            Add(0x400000 + 0x1480 + 23 * 8, 8);
            Put64(0x400000 + 0x1480 + 23 * 8, 0x500000);
            Add(0x500000 + 34 * 16, 12);
            Put64(0x500000 + 34 * 16, 0x600000);
            Add(0x600000, 8);
            Put64(0x600000, Cage);
        }

        uint Raw(int size)
        {
            uint result = allocation | 1;
            allocation += 0x1000;
            Add(Pointer(result), size);
            return result;
        }

        static ulong Pointer(uint tag) => Cage + tag - 1;

        public void Add(ulong a, int n) => regions.Add(a, new byte[n]);

        byte[] Region(ulong a, int n, out int offset)
        {
            foreach (var pair in regions)
                if (a >= pair.Key && a - pair.Key + (ulong)n <= (ulong)pair.Value.Length)
                {
                    offset = (int)(a - pair.Key);
                    return pair.Value;
                }
            throw new CefReadRejected("Unmapped fixture address " + a.ToString("x"));
        }

        public void Put32(ulong a, uint v)
        {
            var b = Region(a, 4, out int o);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o), v);
        }

        public void Put64(ulong a, ulong v)
        {
            var b = Region(a, 8, out int o);
            BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(o), v);
        }

        public byte[] ReadMemory(ulong a, int n)
        {
            if (ElementsAddress != 0 && a < ElementsAddress + 12 && a + (ulong)n > ElementsAddress + 8)
                throw new InvalidOperationException("Reader requested an unselected map slot");
            Requested += n;
            Largest = Math.Max(Largest, n);
            var b = Region(a, n, out int o);
            var result = b.AsSpan(o, n).ToArray();
            if (ChangeAfterStateRead && a == StateAddress && n == 24)
            {
                ChangeAfterStateRead = false;
                Put32(StateAddress + 12, 166);
            }
            AfterRead?.Invoke(a, n);
            return result;
        }

        uint Map(int kind, int count = 0, uint descriptors = 0, int words = 3, int start = 3)
        {
            uint map = Raw(40);
            var b = regions[Pointer(map)];
            b[4] = (byte)words;
            b[5] = (byte)start;
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), (ushort)kind);
            Put32(Pointer(map) + 12, (uint)count << 10);
            Put32(Pointer(map) + 24, descriptors);
            return map;
        }

        uint String(string text)
        {
            uint result = Raw(12 + text.Length);
            Put32(Pointer(result), stringMap);
            Put32(Pointer(result) + 8, (uint)text.Length);
            Encoding.Latin1.GetBytes(text).CopyTo(regions[Pointer(result)], 12);
            return result;
        }

        uint Object(Dictionary<string, uint> properties, int kind = 1057)
        {
            int start = kind == 1056 ? 7 : 3;
            uint desc = Raw(16 + 12 * properties.Count);
            var b = regions[Pointer(desc)];
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), (ushort)properties.Count);
            uint obj = Raw((start + properties.Count) * 4);
            Put32(Pointer(obj), Map(kind, properties.Count, desc, start + properties.Count, start));
            int i = 0;
            foreach (var (name, value) in properties)
            {
                Put32(Pointer(desc) + 16 + (ulong)i * 12, String(name));
                Put32(Pointer(desc) + 20 + (ulong)i * 12, (uint)i << 20);
                Put32(Pointer(obj) + (ulong)(start + i) * 4, value);
                i++;
            }
            return obj;
        }

        ulong Node(ulong parent)
        {
            ulong n = native;
            native += 128;
            Add(n, 80);
            Put32(n + 16, 2);
            Put64(n + 24, parent);
            return n;
        }

        ulong[] Children(ulong p, int count)
        {
            var a = Enumerable.Range(0, count).Select(_ => Node(p)).ToArray();
            Put64(p + 64, a[0]);
            for (int i = 0; i < a.Length - 1; i++)
                Put64(a[i] + 48, a[i + 1]);
            return a;
        }

        uint Wrapper(ulong n, uint wrapper)
        {
            Put64(Pointer(wrapper) + 20, n);
            ulong handle = native;
            native += 128;
            Add(handle, 8);
            Put64(handle, Cage | wrapper);
            Put64(n + 8, handle);
            return wrapper;
        }

        public SelectionObservation? Read(CefBuildLayout? layout = null) =>
            new CefSelectionLayout(layout ?? Warcraft24371Layouts.Instance.Renderer).Read(
                new(ReadMemory, default),
                Module,
                0x400000,
                DateTimeOffset.UtcNow
            );

        public SelectedLocalMap? ReadLocal() =>
            new CefSelectionLayout(Warcraft24371Layouts.Instance.Renderer)
                .Read(new(ReadMemory, default), Module, 0x400000, DateTimeOffset.UtcNow, true)
                ?.LocalMap;

        public uint External(string text)
        {
            uint s = Raw(20);
            Put32(Pointer(s), Map(26));
            Put32(Pointer(s) + 8, (uint)text.Length);
            ulong resource = native + 24;
            native += 256;
            Add(resource - 24, 32);
            ulong vt = native;
            native += 256;
            Add(vt, 48);
            ulong impl = native;
            native += 256;
            Add(impl, 12 + text.Length);
            Put64(Pointer(s) + 12, resource);
            Put64(resource, vt);
            Put64(resource - 24, impl);
            Put64(vt + 40, Module + 0x32bbde0);
            Put32(impl + 4, (uint)text.Length);
            Encoding.Latin1.GetBytes(text).CopyTo(regions[impl], 12);
            return s;
        }

        public uint DictionaryObject(int cap)
        {
            uint d = Raw(28);
            Put32(Pointer(d), Map(119));
            Put32(Pointer(d) + 16, (uint)cap * 2);
            uint obj = Raw(12);
            Put32(Pointer(obj), Map(177));
            Put32(Pointer(obj) + 4, d);
            return obj;
        }
    }
}
