using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace Wc3.SimpleApi;

internal sealed class CefReadRejected(string detail) : IOException(detail);

internal sealed class CefSelectionMissing(string detail, bool screenMissing = false) : IOException(detail)
{
    internal bool ScreenMissing { get; } = screenMissing;
}

internal sealed class CefBudget(
    Func<ulong, int, byte[]> read,
    CancellationToken token,
    int maximumBytes = 65536,
    int maximumMilliseconds = 100
)
{
    readonly Stopwatch timer = Stopwatch.StartNew();
    public int Attempted { get; private set; }
    public int Received { get; private set; }
    public int Calls { get; private set; }

    public bool HasRoomFor(int bytes, int milliseconds) =>
        maximumBytes - Attempted >= bytes && maximumMilliseconds - timer.ElapsedMilliseconds >= milliseconds;

    public void Check()
    {
        token.ThrowIfCancellationRequested();
        if (timer.ElapsedMilliseconds >= maximumMilliseconds)
            throw new CefReadRejected("Selection read time limit reached");
    }

    public byte[] Read(ulong address, int size)
    {
        Check();
        if (size < 1 || size > 4096 || !NativeBuildProfile.IsUserPointer(address, size))
            throw new CefReadRejected("Invalid selection pointer/size");
        if (size > maximumBytes - Attempted)
            throw new CefReadRejected("Selection byte limit reached");
        Attempted += size;
        Calls++;
        var data = read(address, size);
        Received += Math.Min(size, data.Length);
        if (data.Length != size)
            throw new CefReadRejected("Incomplete selection read");
        return data;
    }

    public uint U32(ulong a) => U32(Read(a, 4), 0);

    public ulong U64(ulong a) => U64(Read(a, 8), 0);

    public static uint U32(byte[] b, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(offset, 4));

    public static ulong U64(byte[] b, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(offset, 8));
}

// Exact V8 8.3 compressed-pointer layout. No JavaScript/getters/native callbacks
// are executed. Object descriptions and strings are cached only within a sample.
internal sealed class CefV8(CefBudget memory, ulong cage, ulong moduleBase, CefBuildLayout layout)
{
    readonly Dictionary<uint, byte[]> maps = [];
    readonly Dictionary<uint, string?> strings = [];
    public CefBudget Memory => memory;
    internal CefBuildLayout Layout => layout;
    internal CefV8Layout Fields => layout.V8;

    public ulong Pointer(uint value) => cage | value;

    public byte[] Data(uint value, int size)
    {
        if ((value & 3) != 1)
            throw new CefReadRejected("Expected a strong V8 object");
        return memory.Read(Pointer(value) - 1, size);
    }

    public byte[] Map(uint value)
    {
        uint map = CefBudget.U32(Data(value, 4), 0);
        if (!maps.TryGetValue(map, out var data))
            maps[map] = data = Data(map, Fields.MapSize);
        return data;
    }

    public int Kind(uint value) =>
        (value & 1) == 0
            ? -1
            : BinaryPrimitives.ReadUInt16LittleEndian(Map(value).AsSpan(Fields.InstanceType, sizeof(ushort)));

    public static int Smi(uint value)
    {
        if ((value & 1) != 0)
            throw new CefReadRejected("Expected a small integer");
        return unchecked((int)value) >> 1;
    }

    public string? String(uint value, int depth = 0)
    {
        if (depth > 4)
            throw new CefReadRejected("String recursion limit");
        if (strings.TryGetValue(value, out var cached))
            return cached;
        int kind = Kind(value);
        if (kind < 0 || kind >= Fields.FirstNonStringType)
            return null;
        var header = Data(value, Fields.StringHeaderSize);
        uint length = CefBudget.U32(header, Fields.StringLength);
        if (length > 512)
            throw new CefReadRejected("Selection string too long");
        var representation = CefV8Layout.Representation(kind);
        string? text;
        if (representation == CefV8Layout.StringForm.Thin)
            text = String(CefBudget.U32(Data(value, Fields.ThinSize), Fields.FirstString), depth + 1);
        else if (representation == CefV8Layout.StringForm.Cons)
        {
            var data = Data(value, Fields.ConsSize);
            var a = String(CefBudget.U32(data, Fields.FirstString), depth + 1);
            var b = String(CefBudget.U32(data, Fields.SecondString), depth + 1);
            text = a is null || b is null ? null : a + b;
        }
        else if (representation is CefV8Layout.StringForm.Sequential or CefV8Layout.StringForm.External)
        {
            ulong address = Pointer(value) - 1 + (uint)Fields.StringData;
            if (representation == CefV8Layout.StringForm.External)
            {
                if (CefV8Layout.IsUncachedExternal(kind))
                {
                    ulong resource = CefBudget.U64(Data(value, Fields.ExternalResourceSize), Fields.ExternalResource),
                        vt = memory.U64(resource);
                    if (memory.U64(vt + Fields.ResourceSlot) != moduleBase + Fields.ResourceMethodRva)
                        throw new CefReadRejected("Unknown Blink string resource");
                    ulong impl = memory.U64(resource - Fields.ResourceImplBack);
                    if (memory.U32(impl + Fields.ImplLength) != length)
                        throw new CefReadRejected("String changed during read");
                    address = impl + Fields.ImplData;
                }
                else
                    address = CefBudget.U64(Data(value, Fields.ExternalDataSize), Fields.ExternalData);
            }
            bool latin1 = CefV8Layout.IsOneByteString(kind);
            int size = checked((int)length * (latin1 ? 1 : 2));
            if (size == 0)
                text = "";
            else
            {
                var encoding = latin1 ? Encoding.Latin1 : new UnicodeEncoding(false, false, true);
                text = encoding.GetString(memory.Read(address, size));
            }
        }
        else
            throw new CefReadRejected("Unsupported selection string representation");
        if (text?.Length != length)
            throw new CefReadRejected("Invalid string length");
        strings[value] = text;
        return text;
    }

    public Dictionary<string, uint> Properties(uint obj, bool preactAttributes = false)
    {
        string? PropertyName(uint key)
        {
            if (!preactAttributes || Kind(key) != Fields.SymbolType)
                return String(key);
            var description = CefBudget.U32(Data(key, Fields.SymbolSize), Fields.SymbolDescription);
            return String(description) == "preactattr" ? "@preactattr" : null;
        }
        int kind = Kind(obj);
        if (!Fields.IsReceiver(kind))
            throw new CefReadRejected("Expected JS receiver");
        var data = Data(obj, Fields.ReceiverHeaderSize);
        var map = Map(obj);
        uint props = CefBudget.U32(data, Fields.Properties),
            bits = CefBudget.U32(map, Fields.MapFlags);
        var result = new Dictionary<string, uint>(StringComparer.Ordinal);
        if (kind == Fields.GlobalType || CefV8Layout.HasDictionaryProperties(bits))
        {
            if (Kind(props) != (kind == Fields.GlobalType ? Fields.GlobalDictionaryType : Fields.NameDictionaryType))
                throw new CefReadRejected("Unsupported property dictionary");
            var header = Data(props, Fields.DictionaryHeaderSize);
            int capacity = Smi(CefBudget.U32(header, Fields.DictionaryCapacity));
            if (capacity is < 1 or > 2048 || (capacity & (capacity - 1)) != 0)
                throw new CefReadRejected("Dictionary bounds");
            int width = kind == Fields.GlobalType ? Fields.GlobalEntrySize : Fields.NameEntrySize;
            var entries = new byte[capacity * width];
            for (int i = 0; i < entries.Length; i += 4096)
                memory
                    .Read(
                        Pointer(props) - 1 + (uint)Fields.DictionaryHeaderSize + (ulong)i,
                        Math.Min(4096, entries.Length - i)
                    )
                    .CopyTo(entries, i);
            for (int i = 0; i < capacity; i++)
            {
                int o = i * width;
                uint key = CefBudget.U32(entries, o),
                    value,
                    details;
                if (kind == Fields.GlobalType)
                {
                    if (Kind(key) != Fields.PropertyCellType)
                        continue;
                    var cell = Data(key, Fields.CellSize);
                    key = CefBudget.U32(cell, Fields.CellKey);
                    value = CefBudget.U32(cell, Fields.CellValue);
                    details = CefBudget.U32(cell, Fields.CellDetails) >> 1;
                }
                else
                {
                    value = CefBudget.U32(entries, o + Fields.DictionaryValue);
                    details = CefBudget.U32(entries, o + Fields.DictionaryDetails) >> 1;
                }
                // Accessors cannot become data evidence.
                if (CefV8Layout.IsAccessor(details))
                    continue;
                var name = PropertyName(key);
                if (name is not null && !result.TryAdd(name, value))
                    throw new CefReadRejected("Duplicate property name");
            }
        }
        else
        {
            int count = CefV8Layout.OwnDescriptorCount(bits);
            if (count > 256)
                throw new CefReadRejected("Descriptor bounds");
            uint descriptors = CefBudget.U32(map, Fields.Descriptors);
            var desc = Data(descriptors, Fields.DescriptorHeaderSize + Fields.DescriptorEntrySize * count);
            if (BinaryPrimitives.ReadUInt16LittleEndian(desc.AsSpan(Fields.DescriptorCount, sizeof(ushort))) < count)
                throw new CefReadRejected("Descriptor array changed");
            // Read the in-object fields once, rather than one syscall per field.
            int words = map[Fields.InstanceWords],
                start = map[Fields.FirstInObjectWord];
            if (start > words)
                throw new CefReadRejected("Invalid instance layout");
            var instance = words > 0 ? Data(obj, words * Fields.WordSize) : data;
            for (int i = 0; i < count; i++)
            {
                int entry = Fields.DescriptorHeaderSize + i * Fields.DescriptorEntrySize;
                uint key = CefBudget.U32(desc, entry + Fields.DescriptorKey);
                uint details = CefBudget.U32(desc, entry + Fields.DescriptorDetails) >> 1;
                uint value = CefBudget.U32(desc, entry + Fields.DescriptorValue);
                if (CefV8Layout.IsAccessor(details))
                    continue;
                var name = PropertyName(key);
                if (name is null)
                    continue;
                if (CefV8Layout.IsField(details))
                {
                    if (CefV8Layout.IsUnboxedDouble(details))
                        continue; // unboxed double; never treat it as a pointer/Smi
                    int field = CefV8Layout.FieldIndex(details),
                        inside = words - start;
                    value =
                        field < inside
                            ? CefBudget.U32(instance, (start + field) * Fields.WordSize)
                            : memory.U32(
                                Pointer(props)
                                    - 1
                                    + (uint)Fields.PropertyArrayData
                                    + (ulong)(field - inside) * (uint)Fields.WordSize
                            );
                }
                if (!result.TryAdd(name, value))
                    throw new CefReadRejected("Duplicate descriptor name");
            }
        }
        if (memory.U32(Pointer(obj) - 1) != CefBudget.U32(data, 0))
            throw new CefReadRejected("Object map changed during read");
        return result;
    }

    public static uint Required(Dictionary<string, uint> values, string key) =>
        values.TryGetValue(key, out var value) ? value : throw new CefSelectionMissing("Menu property unavailable");
}
