using System.Drawing;

namespace Wc3.SimpleApi;

internal sealed partial class CefLobbyViewport
{
    // The multiplayer MatchLobby has up to two columns of team containers. Empty and
    // computer slots occupy real rows. Read the field of the mounted row itself.
    internal SelectionReadResult RoomSnapshot(CefSelectionLayout.Owner owner)
    {
        ulong Path(ulong node, IEnumerable<int> path)
        {
            foreach (int index in path)
                node = Child(node, index);
            return node;
        }
        string[] Classes(ulong node)
        {
            var attributes = v.Properties(CefV8.Required(v.Properties(Wrapper(node), true), "@preactattr"));
            return attributes.TryGetValue("className", out var classes)
                ? v.String(classes)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []
                : [];
        }
        bool HasClass(ulong node, string name) => Classes(node).Contains(name);
        ulong Grid() => Path(Node(Property(owner.Component, "base")), menu.RoomGrid);
        ulong grid = Grid();
        Require(HasClass(grid, "MatchLobby-LeftPanel-Grid-MP"));
        ulong header = Child(Child(grid, menu.RoomHeader), 0);
        Require(HasClass(header, "Multi-Header-Title-Large"));
        var (layout, headerFrame) = Box(header);
        ulong layer = R.U64(R.U64(layout + geometry.LayerHandle));
        Require(R.U64(layer + geometry.LayerLayout) == layout);
        var headerSurface = LayerBounds(layer, headerFrame);
        ulong labelNode = Child(header, 0),
            nameNode = Child(header, 1);
        var title = Box(labelNode).Frame;
        var nameBox = Box(nameNode).Frame;
        var cell = headerSurface.Bounds;
        var headerSpace = cell with { Height = Math.Clamp(Math.Min(title.Top, nameBox.Top), 0, cell.Height) };
        float textRight = cell.Left + Math.Max(title.Right, nameBox.Right);
        var besideName = RectangleF.Intersect(
            cell,
            RectangleF.FromLTRB(textRight, cell.Top + nameBox.Top, cell.Right, cell.Top + nameBox.Bottom)
        );
        ulong scroller = Path(grid, menu.RoomScroller);
        Require(HasClass(scroller, "GameLobby-PlayersFrame"));
        var surface = ReadSurface(scroller, allowUnscrollable: true);
        Require(surface.View == headerSurface.View && headerSpace.Bottom <= surface.Bounds.Top);
        if (besideName.Bottom > surface.Bounds.Top)
            besideName = RectangleF.Empty;
        var lobbyName = v.String(CefV8.Required(owner.Values, "lobbyName")) ?? "";
        var rows = new List<RoomPlayerField>();
        var slots = new HashSet<int>();
        var edges = new List<(ulong Address, ulong Value)>();
        var boxes = new List<(ulong Node, RectangleF Frame)>();
        var bindings = new List<(ulong Node, RoomPlayerField Field)>();
        ulong Edge(ulong address)
        {
            ulong value = R.U64(address);
            edges.Add((address, value));
            return value;
        }
        IEnumerable<ulong> Children(ulong parent, int limit)
        {
            ulong child = Edge(parent + dom.FirstChild);
            for (int count = 0; child != 0; count++)
            {
                Require(count < limit && Edge(child + dom.Parent) == parent);
                yield return child;
                child = Edge(child + dom.NextSibling);
            }
        }
        RectangleF RelativeBox(ulong node, RectangleF parent)
        {
            var box = Box(node).Frame;
            boxes.Add((node, box));
            box.Offset(parent.Location);
            return box;
        }
        ulong FieldChild(ulong parent, bool second = false)
        {
            ulong child = Edge(parent + dom.FirstChild);
            if (second)
                child = Edge(child + dom.NextSibling);
            Require(child != 0 && Edge(child + dom.Parent) == parent);
            return child;
        }
        uint Player(ulong node) => Property(Property(Property(Wrapper(node), "_component"), "props"), "player");
        bool seenLeft = false,
            seenRight = false;
        int rowCount = 0;
        float? previousRight = null;
        var content = surface.Bounds;
        content.Offset(0, -surface.Scroll);
        foreach (ulong column in Children(scroller, 2))
        {
            var classes = Classes(column);
            bool left = classes.Contains("GameLobby-PlayersFrame-Left"),
                right = classes.Contains("GameLobby-PlayersFrame-Right");
            Require(left != right && !seenRight && !(left && seenLeft));
            seenLeft |= left;
            seenRight |= right;
            RectangleF? columnBox = null;
            foreach (ulong team in Children(column, 33))
            {
                Require(HasClass(team, "TeamContainer"));
                RectangleF? teamBox = null;
                foreach (ulong row in Children(team, 33).Skip(1)) // First child is the team heading.
                {
                    Require(++rowCount <= 32);
                    ulong inner = FieldChild(row);
                    var rowClasses = Classes(inner);
                    if (rowClasses.Contains("GameLobby-EmptyRow"))
                        continue;
                    Require(rowClasses.Contains("Player-Row"));
                    var data = v.Properties(Player(row));
                    if (
                        CefV8.Smi(CefV8.Required(data, "slotType")) != 0
                        || !data.TryGetValue("name", out var nameValue)
                    )
                        continue;
                    int slot = CefV8.Smi(CefV8.Required(data, "slot"));
                    Require(slot is >= 0 and < 32 && slots.Add(slot));
                    var name = RowText(nameValue);
                    if (name == null || !BattleTag.TryParse(name, out _))
                        continue;
                    // A vacant side can have mounted slots but no measurable
                    // layout. Only drawable player fields need ancestor boxes.
                    columnBox ??= RelativeBox(column, content);
                    teamBox ??= RelativeBox(team, columnBox.Value);
                    var rowBox = RelativeBox(row, teamBox.Value);
                    if (!surface.Bounds.IntersectsWith(rowBox))
                        continue;
                    float gutterLeft = previousRight ?? (left ? 0 : columnBox.Value.Left);
                    var innerBox = RelativeBox(inner, rowBox);
                    ulong field = FieldChild(inner, second: true),
                        button = FieldChild(field),
                        label = FieldChild(button),
                        tag = FieldChild(label);
                    Require(HasClass(tag, "nameTag"));
                    var fieldBox = RelativeBox(field, innerBox);
                    var tagBox = RelativeBox(tag, RelativeBox(label, RelativeBox(button, fieldBox)));
                    if (!surface.Bounds.Contains(fieldBox) || !fieldBox.IntersectsWith(tagBox))
                        continue;
                    bindings.Add((row, new(slot, name, fieldBox, tagBox.Right, innerBox.Left, gutterLeft)));
                }
            }
            if (columnBox.HasValue)
                previousRight = columnBox.Value.Right;
        }
        slots.Clear();
        foreach (var binding in bindings)
        {
            var data = v.Properties(Player(binding.Node));
            if (CefV8.Smi(CefV8.Required(data, "slotType")) != 0 || !data.TryGetValue("name", out var name))
                continue;
            int slot = CefV8.Smi(CefV8.Required(data, "slot"));
            Require(slot is >= 0 and < 32 && slots.Add(slot));
            if (slot == binding.Field.Slot && RowText(name) == binding.Field.Name)
                rows.Add(binding.Field);
        }
        var latest = v.Properties(Property(owner.Component, "state"));
        Require(
            (seenLeft || seenRight)
                && boxes.All(b => Box(b.Node).Frame == b.Frame)
                && edges.All(e => R.U64(e.Address) == e.Value)
                && Grid() == grid
                && Path(grid, menu.RoomScroller) == scroller
                && ReadSurface(scroller, allowUnscrollable: true) == surface
                && Child(Child(grid, menu.RoomHeader), 0) == header
                && Box(header) == (layout, headerFrame)
                && LayerBounds(layer, headerFrame) == headerSurface
                && Child(header, 0) == labelNode
                && Child(header, 1) == nameNode
                && Box(labelNode).Frame == title
                && Box(nameNode).Frame == nameBox
                && v.String(CefV8.Required(latest, "lobbyName")) == lobbyName
        );
        return new(null, "Joined lobby fields")
        {
            Room = new(surface.View, lobbyName, headerSpace, rows)
            {
                BesideGameName = besideName,
                PlayerBounds = surface.Bounds,
                ScrollY = surface.Scroll,
            },
        };
    }
}
