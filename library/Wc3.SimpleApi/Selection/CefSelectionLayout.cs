namespace Wc3.SimpleApi;

// A versioned structure walk, never a heap/region search. No object addresses
// are retained across attempts; only a validated dictionary bucket hint survives.
internal sealed class CefSelectionLayout(CefBuildLayout layout)
{
    readonly Dictionary<ulong, int> documentBuckets = [];
    int preferredChild = 4;
    readonly CefContextLayout roots = layout.Context;
    readonly BlinkNodeLayout dom = layout.Node;

    public SelectionObservation? Read(CefBudget r, ulong module, ulong teb, DateTimeOffset now) =>
        Read(r, module, teb, now, false)?.Observation;

    internal SelectionReadResult? Read(
        CefBudget r,
        ulong module,
        ulong teb,
        DateTimeOffset now,
        bool createGame,
        bool viewport = false,
        bool joinedRoom = false,
        bool readHostField = false
    )
    {
        ulong singleton = r.U64(module + roots.DescriptorPointerRva);
        if (singleton != module + roots.DescriptorRva)
            throw new CefReadRejected("CEF state singleton mismatch");
        var slot = r.Read(singleton, roots.DescriptorSize);
        uint index = CefBudget.U32(slot, 0),
            generation = CefBudget.U32(slot, roots.Generation),
            tlsIndex = r.U32(module + roots.TlsIndexRva);
        if (index > 255 || tlsIndex > 1087)
            throw new CefReadRejected("TLS bounds");
        ulong tlsAddress =
            tlsIndex < roots.InlineSlots
                ? teb + roots.TebSlots + sizeof(ulong) * tlsIndex
                : r.U64(teb + roots.TebExpansion) + sizeof(ulong) * (tlsIndex - roots.InlineSlots);
        ulong tls = r.U64(tlsAddress) & ~3UL;
        if (tls == 0)
            return null;
        var entry = r.Read(tls + roots.EntryStride * index, roots.EntrySize);
        ulong manager = CefBudget.U64(entry, 0);
        if (CefBudget.U32(entry, roots.EntryGeneration) != generation || manager == 0)
            return null;
        ulong isolate = r.U64(manager),
            head = r.U64(isolate + roots.ContextHead),
            undefined = r.U64(isolate + roots.UndefinedRoot),
            context = head;
        var seen = new HashSet<ulong>();
        for (int i = 0; i < 8 && context != undefined; i++)
        {
            if (
                (context & 3) != 1
                || !seen.Add(context)
                || (context & 0xffffffff00000000UL) != (isolate & 0xffffffff00000000UL)
            )
                throw new CefReadRejected("Native context chain mismatch");
            var v = new CefV8(r, context & 0xffffffff00000000UL, module, layout);
            var ctx = v.Data((uint)context, roots.ContextSize);
            if (
                v.Kind((uint)context) != v.Fields.ContextType
                || CefBudget.U32(ctx, v.Fields.FixedArrayLength) != roots.EncodedLength
            )
                throw new CefReadRejected("Native context type/length mismatch");
            uint global = CefBudget.U32(ctx, roots.GlobalObject);
            uint? document = Document(v, context, global);
            if (document.HasValue)
            {
                ulong doc = CefBudget.U64(v.Data(document.Value, dom.WrapperSize), dom.NativeNode),
                    node = doc;
                var edges = new List<(ulong Address, ulong Value)>();
                ulong Edge(ulong address)
                {
                    ulong value = r.U64(address);
                    edges.Add((address, value));
                    return value;
                }
                if (r.U64(r.U64(doc + dom.WrapperHandle)) != v.Pointer(document.Value))
                    throw new CefReadRejected("Document backreference changed");
                foreach (int childIndex in layout.Menu.MenuContainer)
                {
                    if ((r.U32(node + dom.Flags) & dom.HasChildren) == 0)
                        throw new CefSelectionMissing("Menu container unavailable", screenMissing: true);
                    ulong parent = node;
                    node = Edge(parent + dom.FirstChild);
                    for (int n = 0; n < childIndex; n++)
                    {
                        if (r.U64(node + dom.Parent) != parent)
                            throw new CefReadRejected("DOM parent mismatch");
                        node = Edge(node + dom.NextSibling);
                    }
                    if (r.U64(node + dom.Parent) != parent)
                        throw new CefReadRejected("DOM parent mismatch");
                }
                var owner = FindOwner(v, node, createGame, joinedRoom);
                var result =
                    joinedRoom ? new CefLobbyViewport(v, module).RoomSnapshot(owner)
                    : viewport && createGame ? new CefLobbyViewport(v, module).CreateSnapshot(owner)
                    : viewport ? CefLobbyViewport.Read(v, module, owner, now, readHostField)
                    : createGame ? ReadLocal(v, owner)
                    : ReadListing(v, owner, now);
                if (result == null)
                    return null;
                if (createGame)
                {
                    var current = FindOwner(v, node, true);
                    if (
                        current.Node != owner.Node
                        || current.Component != owner.Component
                        || CefV8.Required(current.Values, "maps") != CefV8.Required(owner.Values, "maps")
                        || CefV8.Required(current.Values, "currentDir") != CefV8.Required(owner.Values, "currentDir")
                    )
                        throw new CefReadRejected("Create Game component changed during snapshot");
                    if (result.Viewport is { } picker)
                        result = result with
                        {
                            Viewport = picker with
                            {
                                SelectedId = CefV8.Smi(CefV8.Required(current.Values, "selectedMap")),
                            },
                        };
                    else if (
                        current.ValuesPointer != owner.ValuesPointer
                        || CefV8.Required(current.Values, "selectedMap") != CefV8.Required(owner.Values, "selectedMap")
                    )
                        throw new CefReadRejected("Selected file changed during snapshot");
                }
                if (
                    r.U64(owner.WrapperHandle) != owner.Wrapper
                    || r.U64(isolate + roots.ContextHead) != head
                    || r.U64(manager) != isolate
                    || r.U64(owner.Node + dom.Parent) != node
                    || edges.Any(edge => r.U64(edge.Address) != edge.Value)
                    || (r.U64(tlsAddress) & ~3UL) != tls
                    || !r.Read(tls + roots.EntryStride * index, roots.EntrySize).AsSpan().SequenceEqual(entry)
                    || !r.Read(singleton, roots.DescriptorSize).AsSpan().SequenceEqual(slot)
                    || Document(v, context, global) != document
                )
                    throw new CefReadRejected("Selection changed during snapshot");
                return result;
            }
            context = v.Pointer(CefBudget.U32(ctx, roots.NextContext));
        }
        if (context != undefined)
            throw new CefReadRejected("Native context limit reached");
        return null;
    }

    internal static SelectionReadResult? ReadListing(CefV8 v, Owner owner, DateTimeOffset now)
    {
        int selected = CefV8.Smi(CefV8.Required(owner.Values, "selectedGameId"));
        if (selected == -1)
            return null;
        if (selected < 0)
            throw new CefReadRejected("Invalid selected ID");
        var selectedObject = v.Properties(CefV8.Required(owner.Values, "selectedGameObj"));
        if (CefV8.Smi(CefV8.Required(selectedObject, "id")) != selected)
            throw new CefReadRejected("Selected ID/object disagree");
        string Text(Dictionary<string, uint> props, string key) =>
            v.String(CefV8.Required(props, key)) ?? throw new CefReadRejected("Missing selected text");
        string name = Text(selectedObject, "name"),
            file = Text(selectedObject, "mapFile");
        var mapProperties = v.Properties(CefV8.Required(selectedObject, "mapProperties"));
        string host = Text(mapProperties, "playerHost");
        if (
            file != Text(owner.Values, "selectedMapFile")
            || file.Length == 0
            || host.Length == 0
            || name.Any(char.IsControl)
            || file.Any(char.IsControl)
            || host.Any(char.IsControl)
        )
            throw new CefReadRejected("Invalid selected metadata");
        var again = v.Properties(owner.Component);
        uint state = CefV8.Required(again, "state");
        var final = v.Properties(state);
        var finalObject = v.Properties(CefV8.Required(final, "selectedGameObj"));
        if (
            state != owner.ValuesPointer
            || CefV8.Required(final, "selectedGameId") != CefV8.Required(owner.Values, "selectedGameId")
            || CefV8.Required(final, "selectedGameObj") != CefV8.Required(owner.Values, "selectedGameObj")
            || CefV8.Required(final, "selectedMapFile") != CefV8.Required(owner.Values, "selectedMapFile")
            || new[] { "id", "name", "mapFile", "mapProperties" }.Any(key =>
                CefV8.Required(finalObject, key) != CefV8.Required(selectedObject, key)
            )
            || CefV8.Required(v.Properties(CefV8.Required(finalObject, "mapProperties")), "playerHost")
                != CefV8.Required(mapProperties, "playerHost")
        )
            throw new CefReadRejected("Listing changed during snapshot");
        return new(new(selected, name, file, host, now), "Highlighted lobby read from the verified CEF/V8 profile");
    }

    static SelectionReadResult? ReadLocal(CefV8 v, Owner owner)
    {
        var props = owner.Values;
        int index = CefV8.Smi(CefV8.Required(props, "selectedMap"));
        if (index == -1)
            return null;
        uint maps = CefV8.Required(props, "maps");
        var array = MapArray.Read(v, maps);
        uint entry = array.Entry(v, index);
        var file = ReadMapFile(v, entry, index, array.Length);
        if (MapArray.Read(v, maps) != array || array.Entry(v, index) != entry)
            throw new CefReadRejected("Selected map entry changed during snapshot");
        return new(null, "Highlighted file on Create Game") { LocalMap = file };
    }

    internal readonly record struct MapArray(uint Elements, int Length, int Capacity)
    {
        internal static MapArray Read(CefV8 v, uint maps)
        {
            if (v.Kind(maps) != v.Fields.ArrayType)
                throw new CefReadRejected("Expected a map array");
            var data = v.Data(maps, v.Fields.ArrayHeaderSize);
            uint elements = CefBudget.U32(data, v.Fields.ArrayElements);
            int length = CefV8.Smi(CefBudget.U32(data, v.Fields.ArrayLength));
            if (length is < 0 or > 4096 || v.Kind(elements) != v.Fields.FixedArrayType)
                throw new CefReadRejected("Map array bounds or type");
            int capacity = CefV8.Smi(
                CefBudget.U32(v.Data(elements, v.Fields.FixedArrayHeaderSize), v.Fields.FixedArrayLength)
            );
            if (capacity < length || capacity > 4096)
                throw new CefReadRejected("Map array capacity");
            return new(elements, length, capacity);
        }

        internal uint Entry(CefV8 v, int index) =>
            index >= 0 && index < Length
                ? v.Memory.U32(
                    v.Pointer(Elements) - 1 + (uint)v.Fields.FixedArrayData + (ulong)index * (uint)v.Fields.WordSize
                )
                : throw new CefReadRejected("Map index out of range");
    }

    internal static SelectedLocalMap ReadMapFile(CefV8 v, uint item, int index, int length)
    {
        if (v.Kind(item) != v.Fields.ObjectType)
            throw new CefReadRejected("Expected a map entry");
        var entry = v.Properties(item);
        uint folder = CefV8.Required(entry, "isFolder");
        if (
            v.Kind(folder) != v.Fields.OddballType
            || CefV8.Smi(CefBudget.U32(v.Data(folder, v.Fields.OddballSize), v.Fields.OddballKind)) != 0
        )
            throw new CefReadRejected("Selected entry is not a file");
        string Text(string key) =>
            v.String(CefV8.Required(entry, key)) is { Length: > 0 } text && !text.Any(char.IsControl)
                ? text
                : throw new CefReadRejected("Invalid selected file text");
        var file = new SelectedLocalMap(Text("filepath"), Text("filename"), index, length);
        var final = v.Properties(item);
        if (new[] { "filepath", "filename", "isFolder" }.Any(k => CefV8.Required(final, k) != CefV8.Required(entry, k)))
            throw new CefReadRejected("Map file changed during snapshot");
        return file;
    }

    uint? Document(CefV8 v, ulong context, uint global)
    {
        if (v.Kind(global) != v.Fields.GlobalType)
            throw new CefReadRejected("Invalid global object");
        uint dictionary = CefBudget.U32(v.Data(global, v.Fields.ReceiverHeaderSize), v.Fields.Properties);
        if (v.Kind(dictionary) != v.Fields.GlobalDictionaryType)
            throw new CefReadRejected("Invalid global dictionary");
        int capacity = CefV8.Smi(
            CefBudget.U32(v.Data(dictionary, v.Fields.DictionaryHeaderSize), v.Fields.DictionaryCapacity)
        );
        if (capacity is < 1 or > 2048 || (capacity & (capacity - 1)) != 0)
            throw new CefReadRejected("Global dictionary bounds");
        uint? Entry(int i)
        {
            uint cell = v.Memory.U32(
                v.Pointer(dictionary)
                    - 1
                    + (uint)v.Fields.DictionaryHeaderSize
                    + (ulong)i * (uint)v.Fields.GlobalEntrySize
            );
            if (v.Kind(cell) != v.Fields.PropertyCellType)
                return null;
            var bytes = v.Data(cell, v.Fields.CellSize);
            uint key = CefBudget.U32(bytes, v.Fields.CellKey);
            if (v.Kind(key) != v.Fields.SymbolType)
                return null;
            if (
                v.String(CefBudget.U32(v.Data(key, v.Fields.SymbolSize), v.Fields.SymbolDescription))
                != "Window#DocumentCachedAccessor"
            )
                return null;
            uint wrapper = CefBudget.U32(bytes, v.Fields.CellValue);
            if (v.Kind(wrapper) != v.Fields.WrapperType)
                return null;
            if (documentBuckets.Count >= 8)
                documentBuckets.Clear();
            documentBuckets[context] = i;
            return wrapper;
        }
        if (documentBuckets.TryGetValue(context, out int cached) && cached < capacity && Entry(cached) is { } found)
            return found;
        documentBuckets.Remove(context);
        for (int i = 0; i < capacity; i++)
            if (Entry(i) is { } wrapper)
                return wrapper;
        return null;
    }

    static readonly string[] CreateGameKeys =
    [
        "maps",
        "selectedMap",
        "currentDir",
        "prevDirStack",
        "updateSelectedMap",
    ];

    internal sealed record Owner(
        uint Component,
        uint ValuesPointer,
        Dictionary<string, uint> Values,
        ulong WrapperHandle,
        ulong Wrapper,
        ulong Node
    );

    internal static (uint Component, uint ValuesPointer, Dictionary<string, uint> Values)? ComponentOwner(
        CefV8 v,
        uint component,
        bool createGame,
        bool joinedRoom = false
    )
    {
        var seen = new HashSet<uint>();
        for (int depth = 0; depth <= 8; depth++)
        {
            if (!seen.Add(component))
                throw new CefReadRejected("Component cycle");
            if (v.Kind(component) != v.Fields.ObjectType)
                return null;
            var props = v.Properties(component);
            if (
                props.TryGetValue(createGame ? "props" : "state", out uint state)
                && v.Kind(state) == v.Fields.ObjectType
            )
            {
                var values = v.Properties(state);
                if (
                    joinedRoom
                        ? values.ContainsKey("lobbyName")
                            && values.ContainsKey("teamData")
                            && values.ContainsKey("players")
                            && values.ContainsKey("mapFlags")
                    : createGame ? depth is >= 1 and <= 4 && CreateGameKeys.All(values.ContainsKey)
                    : values.ContainsKey("selectedGameId")
                        && values.ContainsKey("selectedGameObj")
                        && values.ContainsKey("selectedMapFile")
                )
                    return (component, state, values);
            }
            if (!props.TryGetValue("_component", out component))
                return null;
        }
        return null;
    }

    Owner FindOwner(CefV8 v, ulong parent, bool createGame, bool joinedRoom = false)
    {
        var r = v.Memory;
        Owner? Inspect(ulong node)
        {
            if (r.U64(node + dom.Parent) != parent)
                throw new CefReadRejected("Menu child parent mismatch");
            ulong handle = r.U64(node + dom.WrapperHandle);
            if (handle == 0)
                return null;
            ulong wrapper = r.U64(handle);
            if (v.Kind((uint)wrapper) != v.Fields.WrapperType)
                return null;
            if (CefBudget.U64(v.Data((uint)wrapper, dom.WrapperSize), dom.NativeNode) != node)
                throw new CefReadRejected("DOM wrapper backreference mismatch");
            var props = v.Properties((uint)wrapper);
            if (
                props.TryGetValue("_component", out uint component)
                && ComponentOwner(v, component, createGame, joinedRoom) is { } owner
            )
                return new(owner.Component, owner.ValuesPointer, owner.Values, handle, wrapper, node);
            return null;
        }
        ulong first = r.U64(parent + dom.FirstChild),
            node = first;
        for (int i = 0; i < preferredChild && node != 0; i++)
        {
            if (r.U64(node + dom.Parent) != parent)
                throw new CefReadRejected("DOM parent mismatch");
            node = r.U64(node + dom.NextSibling);
        }
        if (node != 0 && Inspect(node) is { } prior)
            return prior;
        node = first;
        var visited = new HashSet<ulong>();
        for (int i = 0; i < 16 && node != 0; i++)
        {
            if (!visited.Add(node))
                throw new CefReadRejected("DOM sibling cycle");
            if (Inspect(node) is { } owner)
            {
                preferredChild = i;
                return owner;
            }
            node = r.U64(node + dom.NextSibling);
        }
        throw new CefSelectionMissing("Selected menu component temporarily unavailable", screenMissing: node == 0);
    }
}
