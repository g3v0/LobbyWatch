using System.Drawing;
using Wc3.SimpleApi;

internal static partial class SelectionTests
{
    internal sealed partial class Fixture
    {
        public ulong ScrollAddress;

        public RoomViewport? ReadRoom() =>
            new CefSelectionLayout(Warcraft24371Layouts.Instance.Renderer)
                .Read(
                    new(ReadMemory, default, 192 * 1024, 1000),
                    Module,
                    0x400000,
                    DateTimeOffset.UtcNow,
                    false,
                    true,
                    true
                )
                ?.Room;

        ulong rowProps,
            rowComponent,
            columnFrame;
        ulong roomList,
            roomScrollArea,
            leftColumn,
            rightColumn,
            leftPlayer,
            leftPlayerInner;

        public void EmptyLeftPlayer()
        {
            Put32(leftPlayer + 20, String(""));
            Put64(leftPlayerInner + 64, 0); // A vacant row has no button or name tag.
            Put64(leftColumn + 56, 0); // Its now-empty column has no drawable layout.
        }

        public void OnlyRoomSide(bool left, bool emptyColumnMounted)
        {
            if (emptyColumnMounted)
            {
                ulong empty = left ? rightColumn : leftColumn;
                Put64(empty + 64, 0); // No team children or layout on this side.
                Put64(empty + 56, 0);
            }
            else if (left)
                Put64(leftColumn + 48, 0);
            else
                Put64(roomList + 64, rightColumn);
        }

        public void RemoveRoomScrollArea() => Put64(roomScrollArea, 0);

        public void ReplaceRoomPlayerDuringRead()
        {
            uint replacement = String("FixturePine#2010");
            AfterRead = (address, size) =>
            {
                if (address != leftPlayer || size != 24)
                    return;
                AfterRead = null;
                Put32(leftPlayer + 20, replacement);
            };
        }

        public LobbyViewport? ReadRows(bool host = false) =>
            new CefSelectionLayout(Warcraft24371Layouts.Instance.Renderer)
                .Read(
                    new(ReadMemory, default, 192 * 1024, 1000),
                    Module,
                    0x400000,
                    DateTimeOffset.UtcNow,
                    false,
                    true,
                    readHostField: host
                )
                ?.Viewport;

        public ulong OptionsScroll,
            HostFrame,
            HostProps;

        public void ChangeHostValue() => Put32(HostProps + 12, String("Another fixture host"));

        uint RowProps(int id) =>
            Object(
                new()
                {
                    ["gameId"] = (uint)(id * 2),
                    ["title"] = String("Fixture row"),
                    ["mapName"] = String("Fixture map"),
                }
            );

        public void ChangeHoveredRow(int id, bool shiftColumn = false)
        {
            var replacement = RowProps(id);
            AfterRead = (address, size) =>
            {
                if (address != rowProps || size != 24)
                    return;
                AfterRead = null;
                Put32(rowComponent + 12, replacement);
                Put32(StateAddress + 12, 14);
                if (shiftColumn)
                {
                    // First read the old geometry, then change the same live cell.
                    AfterRead = (at, count) =>
                    {
                        if (at != columnFrame || count != 16)
                            return;
                        AfterRead = null;
                        Put32(columnFrame, 160 * 64);
                    };
                }
            };
        }

        void BuildViewport(bool browserRows, int browserRowCount)
        {
            ulong Allocate(int size)
            {
                ulong start = native;
                native += 512;
                Add(start, size);
                return start;
            }
            void Rect(ulong address, Rectangle bounds)
            {
                foreach (int n in new[] { bounds.X, bounds.Y, bounds.Width, bounds.Height })
                {
                    Put32(address, (uint)(n * 64));
                    address += 4;
                }
            }
            void Attributes(ulong node, string classes, uint component = 0)
            {
                var values = new Dictionary<string, uint>
                {
                    ["@preactattr"] = Object(new() { ["className"] = String(classes) }),
                };
                if (component != 0)
                    values["_component"] = component;
                Wrapper(node, Object(values, 1056));
            }
            ulong Layout(ulong node, Rectangle frame)
            {
                ulong layout = Allocate(160),
                    data = Allocate(16);
                Put64(node + 56, data);
                Put64(data + 8, layout);
                Put64(layout, Module + 1024);
                Put64(layout + 48, node);
                Rect(layout + 128, frame);
                return layout;
            }
            ulong rootLayer = Allocate(128);
            Rect(rootLayer + 72, new(0, 0, 1920, 1080));
            ulong Layer(ulong layout, Rectangle frame)
            {
                ulong handle = Allocate(8),
                    layer = Allocate(128);
                Put64(layout + 104, handle);
                Put64(handle, layer);
                Put64(layer + 24, layout);
                Put64(layer + 32, rootLayer);
                Rect(layer + 72, frame);
                return layer;
            }
            void ScrollArea(ulong layer)
            {
                ulong area = Allocate(160);
                Put64(layer + 112, area);
                Put64(area + 72, layer);
                Put64(area + 112, area);
                ScrollAddress = area + 148;
            }
            if (browserRows)
            {
                var browser = ScreenNode;
                var menu = Warcraft24371Layouts.Instance.Renderer.Menu;
                foreach (int index in menu.LobbyList.Take(3))
                    browser = Children(browser, index + 1)[index];
                var sides = Children(browser, 2);
                var options = sides[1];
                foreach (int index in new[] { 2, 2, 0 })
                    options = Children(options, index + 1)[index];
                Attributes(options, "ImgDetails-Options");
                Rectangle pane = new(1437, 530, 420, 230);
                ScrollArea(Layer(Layout(options, pane), pane));
                OptionsScroll = ScrollAddress;
                var sections = Children(options, 2);
                Attributes(sections[0], "ImgDetails-DetailsFrame-BottomFade");
                Attributes(sections[1], "ImgDetails-OptionsSection");
                Layout(sections[1], new(24, 10, 332, 16));
                var setting = Children(sections[1], 1)[0];
                uint value = Object(new() { ["value"] = String("fixture-host") });
                HostProps = Pointer(value);
                Attributes(setting, "ImgDetails-GameSettings  ", Object(new() { ["props"] = value }));
                Layout(setting, new(0, 0, 332, 16));
                var host = Children(setting, 2)[1];
                Attributes(host, "ImgDetails-GameSettingsValue");
                HostFrame = Layout(host, new(185, 0, 147, 16)) + 128;
                browser = sides[0];
                foreach (int index in menu.LobbyList.Skip(4))
                    browser = Children(browser, index + 1)[index];
                Attributes(browser, "MatchesGamesListings-List");
                Rectangle bounds = new(50, 90, 1000, Math.Max(500, browserRowCount * 44));
                ScrollArea(Layer(Layout(browser, bounds), bounds));
                var rows = Children(browser, browserRowCount);
                for (int i = 0; i < rows.Length; i++)
                {
                    var props = RowProps(7 + i);
                    var component = Object(new() { ["props"] = props });
                    Attributes(rows[i], "row", component);
                    Layout(rows[i], new(0, 44 * i, 920, 44));
                    var cells = Children(rows[i], 5);
                    var nameColumn = Layout(cells[1], new(130, 0, 300, 44));
                    Layout(cells[4], new(810, 0, 100, 44));
                    if (i == 0)
                    {
                        rowProps = Pointer(props);
                        rowComponent = Pointer(component);
                        columnFrame = nameColumn + 128;
                    }
                }
                return;
            }
            ulong grid = ScreenNode;
            for (int i = 0; i < 4; i++)
                grid = Children(grid, 1)[0];
            Attributes(grid, "MatchLobby-LeftPanel-Grid-MP");
            var panels = Children(grid, 8);
            var header = Children(panels[4], 3)[0];
            Attributes(header, "Multi-Header-Title-Large");
            Rectangle headerBox = new(60, 100, 640, 80);
            Layer(Layout(header, headerBox), headerBox);
            var labels = Children(header, 2);
            Layout(labels[0], new(10, 40, 180, 24));
            Layout(labels[1], new(194, 43, 400, 20));
            var list = Children(Children(Children(panels[6], 1)[0], 1)[0], 1)[0];
            Attributes(list, "GameLobby-PlayersFrame");
            Rectangle surface = new(70, 210, 1280, 400);
            var listLayer = Layer(Layout(list, surface), surface);
            ScrollArea(listLayer);
            roomList = list;
            roomScrollArea = listLayer + 112;
            var columns = Children(list, 2);
            leftColumn = columns[0];
            rightColumn = columns[1];
            for (int i = 0; i < 2; i++)
            {
                var column = columns[i];
                Attributes(column, "GameLobby-PlayersFrame-" + (i == 0 ? "Left" : "Right"));
                Layout(column, new(640 * i, 0, 620, 400));
                var team = Children(column, 1)[0];
                Attributes(team, "TeamContainer");
                Layout(team, new(12, 50, 608, 180));
                var entries = Children(team, 4);
                for (int j = 1; j < 4; j++)
                {
                    var row = entries[j];
                    Layout(row, new(0, (j - 1) * 40, 600, 40));
                    var inner = Children(row, 1)[0];
                    Attributes(inner, j == 3 ? "Player-Row GameLobby-EmptyRow" : "GameLobby-PlayerRow Player-Row");
                    if (j == 3)
                        continue;
                    uint player = Object(
                        new()
                        {
                            ["slotType"] = j == 1 ? 0u : 2u,
                            ["slot"] = i == 0 ? 6u : 24u,
                            ["name"] = String(i == 0 ? "FixtureElm#2001" : "FixtureElm#2002"),
                        }
                    );
                    if (i == 0 && j == 1)
                    {
                        leftPlayer = Pointer(player);
                        leftPlayerInner = inner;
                    }
                    Attributes(
                        row,
                        "GameLobby-PlayerRow-Container",
                        Object(new() { ["props"] = Object(new() { ["player"] = player }) })
                    );
                    if (j != 1)
                        continue;
                    Layout(inner, new(0, 0, 600, 40));
                    ulong field = Children(inner, 2)[1],
                        button = Children(field, 1)[0],
                        name = Children(button, 1)[0],
                        tag = Children(name, 1)[0];
                    Layout(field, new(118, 0, 220, 36));
                    Layout(button, new(0, 0, 220, 36));
                    Layout(name, new(5, 3, 206, 30));
                    Layout(tag, new(5, 0, 95, 28));
                    Attributes(tag, "nameTag");
                }
            }
        }
    }
}
