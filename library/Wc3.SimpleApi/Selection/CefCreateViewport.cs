namespace Wc3.SimpleApi;

internal sealed partial class CefLobbyViewport
{
    internal SelectionReadResult CreateSnapshot(CefSelectionLayout.Owner owner)
    {
        uint maps = CefV8.Required(owner.Values, "maps");
        var array = CefSelectionLayout.MapArray.Read(v, maps);
        int selected = CefV8.Smi(CefV8.Required(owner.Values, "selectedMap"));
        uint Attributes(ulong node) => CefV8.Required(v.Properties(Wrapper(node), true), "@preactattr");
        ulong Container()
        {
            ulong node = Node(Property(owner.Component, "base"));
            foreach (int index in menu.CreateList)
                node = Child(node, index);
            Require(v.String(Property(Attributes(node), "className")) == menu.CreateListClass);
            uint component = Property(Wrapper(node), "_component");
            Require(Property(Property(component, "props"), "maps") == maps);
            return node;
        }
        ulong Inner(ulong container)
        {
            foreach (int index in menu.CreateScroller)
                container = Child(container, index);
            return container;
        }
        ulong container = Container(),
            list = Inner(container);
        Require(v.String(Property(Attributes(list), "className")) == menu.CreateScrollerClass);
        var surface = ReadSurface(list);
        ulong first = R.U64(list + dom.FirstChild),
            last = R.U64(list + dom.LastChild);
        var rows = new List<LobbyViewportRow>();
        var checks =
            new List<(
                ulong Node,
                ulong Next,
                uint Item,
                int Index,
                System.Drawing.RectangleF Box,
                SelectedLocalMap? File
            )>();
        float height = 0;
        if (array.Length != 0)
        {
            var head = Box(first).Frame;
            var tail = Box(last).Frame;
            height = head.Height;
            Require(height is >= 12 and <= 200 && (array.Length == 1 ? first == last : tail.Y > head.Y));
            int index =
                array.Length <= 1
                    ? 0
                    : Math.Clamp(
                        (int)MathF.Floor((surface.Scroll - head.Y) / (tail.Y - head.Y) * (array.Length - 1)),
                        0,
                        array.Length - 1
                    );
            ulong Step(ulong n, bool forward)
            {
                Require(R.U64(n + dom.Parent) == list);
                return R.U64(n + (forward ? dom.NextSibling : dom.PreviousSibling));
            }
            bool fromHead = index <= array.Length / 2;
            ulong node = fromHead ? first : last;
            for (int i = fromHead ? index : array.Length - index - 1; i > 0; i--)
                node = Step(node, fromHead);
            // The back-directory row can have a different margin. The estimate
            // only chooses a starting node. Measured boxes decide visibility.
            while (index > 0 && Box(node).Frame.Y > surface.Scroll)
            {
                node = Step(node, false);
                index--;
            }
            for (int i = 0; node != 0; i++, index++)
            {
                Require(i < 64 && index < array.Length && R.U64(node + dom.Parent) == list);
                var row = Box(node).Frame;
                float center = row.Y + row.Height / 2 - surface.Scroll;
                if (row.Top - surface.Scroll >= surface.Bounds.Height)
                    break;
                ulong next = R.U64(node + dom.NextSibling);
                if (center >= row.Height / 4 && center <= surface.Bounds.Height - row.Height / 4)
                {
                    uint attrs = Attributes(node);
                    var fields = v.Properties(attrs);
                    Require(v.String(CefV8.Required(fields, "id")) == menu.CreateRowIdPrefix + index);
                    string classes = v.String(CefV8.Required(fields, "className")) ?? "";
                    uint item = array.Entry(v, index);
                    SelectedLocalMap? file = null;
                    if (classes.Contains(menu.FileRowClass, StringComparison.Ordinal))
                    {
                        file = CefSelectionLayout.ReadMapFile(v, item, index, array.Length);
                        var medal = Box(Child(node, menu.CreateEmblemColumn)).Frame;
                        var label = Box(Child(node, menu.CreateLabelColumn)).Frame;
                        float gap = label.Left - medal.Right;
                        Require(gap >= 6 && label.Left < row.Width && row.Height is >= 12 and <= 200);
                        float left = surface.Bounds.Left + row.Left;
                        rows.Add(
                            new(
                                index,
                                null,
                                null,
                                left + medal.Right + gap / 2,
                                left + row.Width,
                                surface.Bounds.Top + center
                            )
                            {
                                LocalFile = file,
                                IconSpace = Math.Min(gap - 1, row.Height * .39f),
                            }
                        );
                    }
                    else
                        Require(
                            classes.Contains(menu.FolderRowClass, StringComparison.Ordinal)
                                || classes.Contains(menu.BackRowClass, StringComparison.Ordinal)
                        );
                    checks.Add((node, next, item, index, row, file));
                }
                node = next;
            }
        }
        else
            Require(first == 0 && last == 0);
        foreach (var row in checks)
        {
            var fields = v.Properties(Attributes(row.Node));
            string classes = v.String(CefV8.Required(fields, "className")) ?? "";
            Require(
                R.U64(row.Node + dom.Parent) == list
                    && R.U64(row.Node + dom.NextSibling) == row.Next
                    && Box(row.Node).Frame == row.Box
                    && v.String(CefV8.Required(fields, "id")) == menu.CreateRowIdPrefix + row.Index
                    && (
                        row.File != null
                            ? classes.Contains(menu.FileRowClass, StringComparison.Ordinal)
                            : classes.Contains(menu.FolderRowClass, StringComparison.Ordinal)
                                || classes.Contains(menu.BackRowClass, StringComparison.Ordinal)
                    )
                    && array.Entry(v, row.Index) == row.Item
            );
            if (row.File != null)
                Require(CefSelectionLayout.ReadMapFile(v, row.Item, row.Index, array.Length) == row.File);
        }
        Require(
            Container() == container
                && Inner(container) == list
                && R.U64(list + dom.FirstChild) == first
                && R.U64(list + dom.LastChild) == last
                && ReadSurface(list) == surface
                && CefSelectionLayout.MapArray.Read(v, maps) == array
        );
        return new(null, "Create Game map picker")
        {
            Viewport = new(surface.View.Width, surface.View.Height, height, selected, rows.AsReadOnly())
            {
                CreateGame = true,
            },
        };
    }
}
