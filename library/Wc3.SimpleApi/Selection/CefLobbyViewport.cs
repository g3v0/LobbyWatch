using System.Buffers.Binary;
using System.Drawing;

namespace Wc3.SimpleApi;

// Blizzard CEF 83 only. All reads descend from the verified Custom Games
// component. Blink LayoutUnits are signed 26.6 fixed point; ScrollOffset is float.
internal sealed partial class CefLobbyViewport(CefV8 v, ulong module)
{
    readonly BlinkNodeLayout dom = v.Layout.Node;
    readonly BlinkViewportLayout geometry = v.Layout.Viewport;
    readonly WarcraftMenuLayout menu = v.Layout.Menu;
    CefBudget R => v.Memory;

    static void Require(bool valid)
    {
        if (!valid)
            throw new CefReadRejected("Custom Games viewport changed or is unavailable");
    }

    uint Property(uint receiver, string key) => CefV8.Required(v.Properties(receiver), key);

    string? RowText(uint value)
    {
        // A string representation we cannot decode makes this row pending.
        // All identity, geometry, time and byte checks still apply to the sample.
        try
        {
            return v.String(value);
        }
        catch (Exception e) when (e is CefReadRejected or System.Text.DecoderFallbackException)
        {
            R.Check();
            return null;
        }
    }

    ulong Node(uint wrapper)
    {
        Require(v.Kind(wrapper) == v.Fields.WrapperType);
        ulong node = CefBudget.U64(v.Data(wrapper, dom.WrapperSize), dom.NativeNode);
        Require(R.U64(R.U64(node + dom.WrapperHandle)) == v.Pointer(wrapper));
        return node;
    }

    uint Wrapper(ulong node)
    {
        ulong p = R.U64(R.U64(node + dom.WrapperHandle));
        Require(p == v.Pointer((uint)p) && Node((uint)p) == node);
        return (uint)p;
    }

    ulong Child(ulong parent, int index)
    {
        Require((R.U32(parent + dom.Flags) & dom.HasChildren) != 0);
        ulong node = R.U64(parent + dom.FirstChild);
        for (int i = 0; i < index; ++i)
        {
            Require(node != 0 && R.U64(node + dom.Parent) == parent);
            node = R.U64(node + dom.NextSibling);
        }
        Require(node != 0 && R.U64(node + dom.Parent) == parent);
        return node;
    }

    RectangleF Rect(byte[] bytes, int start)
    {
        float Unit(int i) =>
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start + i)) / geometry.LayoutUnitsPerPixel;
        return new(Unit(0), Unit(4), Unit(8), Unit(12));
    }

    (ulong Layout, RectangleF Frame) Box(ulong node)
    {
        ulong data = R.U64(node + dom.LayoutData);
        if ((R.U32(node + dom.Flags) & dom.HasRareData) != 0)
            data = R.U64(data + geometry.RareNodeData);
        ulong layout = R.U64(data + geometry.LayoutObject);
        ulong vt = R.U64(layout);
        Require(vt >= module && vt < module + (uint)v.Layout.ImageSize && R.U64(layout + geometry.LayoutNode) == node);
        var frame = Rect(R.Read(layout + geometry.Frame, 16), 0);
        Require(frame.Width > 0 && frame.Height > 0);
        return (layout, frame);
    }

    sealed record Surface(RectangleF Bounds, SizeF View, float Scroll, ulong Area);

    Surface ReadSurface(ulong list, bool allowUnscrollable = false)
    {
        var (layout, frame) = Box(list);
        ulong layer = R.U64(R.U64(layout + geometry.LayerHandle));
        Require(R.U64(layer + geometry.LayerLayout) == layout);
        ulong area = R.U64(layer + geometry.LayerScrollArea);
        float scroll = 0;
        if (area != 0)
        {
            Require(R.U64(area + geometry.AreaLayer) == layer && R.U64(area + geometry.AreaSelf) == area);
            scroll = BitConverter.UInt32BitsToSingle(R.U32(area + geometry.ScrollY));
            Require(float.IsFinite(scroll) && scroll >= 0 && scroll < 1_000_000);
        }
        else
            Require(allowUnscrollable);
        var (bounds, view) = LayerBounds(layer, frame);
        return new(bounds, view, scroll, area);
    }

    (RectangleF Bounds, SizeF View) LayerBounds(ulong layer, RectangleF frame)
    {
        var origin = PointF.Empty;
        var seen = new HashSet<ulong>();
        RectangleF layerBox;
        do
        {
            Require(seen.Count < 20 && seen.Add(layer));
            var data = R.Read(layer + geometry.LayerLayout, geometry.LayerSampleSize);
            layerBox = Rect(data, geometry.BoxInSample);
            if (seen.Count == 1)
                Require(layerBox.Size == frame.Size);
            origin.X += layerBox.X;
            origin.Y += layerBox.Y;
            layer = CefBudget.U64(data, geometry.ParentInSample);
        } while (layer != 0);
        var bounds = new RectangleF(origin, frame.Size);
        Require(
            layerBox.Width is >= 320 and <= 16384
                && layerBox.Height is >= 200 and <= 16384
                && bounds.Left >= 0
                && bounds.Top >= 0
                && bounds.Right <= layerBox.Width + 1
                && bounds.Bottom <= layerBox.Height + 1
        );
        return (bounds, layerBox.Size);
    }

    public static SelectionReadResult Read(
        CefV8 v,
        ulong module,
        CefSelectionLayout.Owner owner,
        DateTimeOffset now,
        bool readHostField
    )
    {
        var decoder = new CefLobbyViewport(v, module);
        return new(null, "Custom Games renderer viewport") { Viewport = decoder.Snapshot(owner, now, readHostField) };
    }

    LobbyViewport Snapshot(CefSelectionLayout.Owner owner, DateTimeOffset now, bool readHostField)
    {
        uint root = Property(owner.Component, "base");
        ulong list = Node(root);
        foreach (int index in menu.LobbyList)
            list = Child(list, index);
        var attrs = CefV8.Required(v.Properties(Wrapper(list), preactAttributes: true), "@preactattr");
        Require(v.String(Property(attrs, "className")) == menu.LobbyListClass);
        var surface = ReadSurface(list);
        ulong first = R.U64(list + dom.FirstChild),
            node = first;
        var rows = new List<LobbyViewportRow>();
        var checkedRows =
            new List<(
                ulong Node,
                uint Component,
                LobbyViewportRow Row,
                RectangleF Frame,
                (float Left, float Right) Columns,
                ulong Next
            )>();
        var ids = new HashSet<int>();
        (int Id, string? Name, string? Map) Identity(uint component)
        {
            var p = v.Properties(Property(component, "props"));
            return (
                CefV8.Smi(CefV8.Required(p, "gameId")),
                RowText(CefV8.Required(p, "title")),
                RowText(CefV8.Required(p, "mapName"))
            );
        }
        (float Left, float Right) Columns(ulong row)
        {
            var name = Box(Child(row, menu.LobbyNameColumn)).Frame;
            var ping = Box(Child(row, menu.LobbyPingColumn)).Frame;
            Require(name.Left >= 0 && ping.Left > name.Right);
            return (name.Left, ping.Right);
        }
        float rowHeight = 0;
        if (first != 0)
        {
            var firstFrame = Box(first).Frame;
            rowHeight = firstFrame.Height;
            Require(rowHeight is >= 12 and <= 200);
            int skip = (int)MathF.Max(0, MathF.Floor((surface.Scroll - firstFrame.Y) / rowHeight));
            Require(skip < 4096);
            for (int i = 0; i < skip; i++)
            {
                Require(node != 0 && R.U64(node + dom.Parent) == list);
                node = R.U64(node + dom.NextSibling);
            }
            for (int i = 0; node != 0; i++)
            {
                Require(i < 64 && R.U64(node + dom.Parent) == list);
                var row = Box(node).Frame;
                Require(row.Height == rowHeight && Math.Abs(row.Y - firstFrame.Y - (skip + i) * rowHeight) < 1);
                float center = row.Y + row.Height / 2 - surface.Scroll;
                if (center >= surface.Bounds.Height)
                    break;
                ulong next = R.U64(node + dom.NextSibling);
                if (center >= row.Height / 4 && center <= surface.Bounds.Height - row.Height / 4)
                {
                    uint component = Property(Wrapper(node), "_component");
                    var (id, name, map) = Identity(component);
                    var columns = Columns(node);
                    Require(id >= 0 && columns.Right <= row.Width + 1 && ids.Add(id));
                    var candidate = new LobbyViewportRow(
                        id,
                        name,
                        map,
                        surface.Bounds.X + row.X + columns.Left,
                        surface.Bounds.X + row.X + columns.Right,
                        surface.Bounds.Top + center
                    );
                    checkedRows.Add((node, component, candidate, row, columns, next));
                }
                node = next;
            }
        }
        ids.Clear();
        foreach (var item in checkedRows)
        {
            Require(
                R.U64(item.Node + dom.Parent) == list
                    && R.U64(item.Node + dom.NextSibling) == item.Next
                    && Box(item.Node).Frame == item.Frame
                    && Columns(item.Node) == item.Columns
            );
            uint component = Property(Wrapper(item.Node), "_component");
            var identity = Identity(component);
            Require(identity.Id >= 0 && ids.Add(identity.Id));
            // A mounted row can be reused for a different game between passes.
            // Its verdict must go, but the other verified rows can be published.
            var row = item.Row;
            if (component == item.Component && identity == (row.Id, row.Name, row.MapName))
                rows.Add(row);
        }
        ulong current = Node(Property(owner.Component, "base"));
        foreach (int index in menu.LobbyList)
            current = Child(current, index);
        // Hover/selection may replace props while the displayed identities and
        // boxes stay the same. Report the latest selection independently.
        int selected = CefV8.Smi(Property(Property(owner.Component, "state"), "selectedGameId"));
        Require(current == list && R.U64(list + dom.FirstChild) == first);
        var final = ReadSurface(list);
        int recycled = checkedRows.Count - rows.Count;
        if (final != surface)
        {
            // A wheel tick between walks need not discard the entire sample.
            // The node, columns, row frame and identity still have to match twice.
            // Only translate measured rows and leave newly exposed rows for the next read.
            float delta = final.Scroll - surface.Scroll;
            Require(
                final.Bounds == surface.Bounds
                    && final.View == surface.View
                    && final.Area == surface.Area
                    && Math.Abs(delta) <= rowHeight
            );
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                var row = rows[i];
                float center = row.CenterY - delta;
                if (center < final.Bounds.Top + rowHeight / 4 || center > final.Bounds.Bottom - rowHeight / 4)
                    rows.RemoveAt(i);
                else
                    rows[i] = row with { CenterY = center };
            }
            Require(rows.Count > 0);
        }
        // Leave headroom for the final root checks. Rows take priority over the optional pane.
        var field =
            readHostField && selected >= 0 && R.HasRoomFor(40 * 1024, 20)
                ? SelectedHost(owner, selected, now, surface.View)
                : null;
        return new(surface.View.Width, surface.View.Height, rowHeight, selected, rows.AsReadOnly())
        {
            HostField = field,
            RecycledRows = recycled,
            ScrollAdjusted = final.Scroll != surface.Scroll,
        };
    }
}
