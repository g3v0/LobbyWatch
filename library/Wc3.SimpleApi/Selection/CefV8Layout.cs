namespace Wc3.SimpleApi;

// Byte positions and instance types for the menu renderer’s compressed V8 heap.
internal sealed record CefV8Layout
{
    public int MapSize { get; init; } = 40;
    public int InstanceWords { get; init; } = 4;
    public int FirstInObjectWord { get; init; } = 5;
    public int InstanceType { get; init; } = 8;
    public int MapFlags { get; init; } = 12;
    public int Descriptors { get; init; } = 24;
    public int Properties { get; init; } = 4;
    public int ReceiverHeaderSize { get; init; } = 12;

    public int ArrayHeaderSize { get; init; } = 16;
    public int ArrayElements { get; init; } = 8;
    public int ArrayLength { get; init; } = 12;
    public int FixedArrayLength { get; init; } = 4;
    public int FixedArrayData { get; init; } = 8;
    public int FixedArrayHeaderSize { get; init; } = 8;
    public int WordSize { get; init; } = 4;

    public int DictionaryHeaderSize { get; init; } = 28;
    public int DictionaryCapacity { get; init; } = 16;
    public int GlobalEntrySize { get; init; } = 4;
    public int NameEntrySize { get; init; } = 12;
    public int DictionaryValue { get; init; } = 4;
    public int DictionaryDetails { get; init; } = 8;
    public int CellSize { get; init; } = 16;
    public int CellKey { get; init; } = 4;
    public int CellDetails { get; init; } = 8;
    public int CellValue { get; init; } = 12;

    public int DescriptorHeaderSize { get; init; } = 16;
    public int DescriptorEntrySize { get; init; } = 12;
    public int DescriptorCount { get; init; } = 4;
    public int DescriptorKey { get; init; } = 0;
    public int DescriptorDetails { get; init; } = 4;
    public int DescriptorValue { get; init; } = 8;
    public int PropertyArrayData { get; init; } = 8;

    public int StringHeaderSize { get; init; } = 12;
    public int StringLength { get; init; } = 8;
    public int StringData { get; init; } = 12;
    public int ThinSize { get; init; } = 16;
    public int ConsSize { get; init; } = 20;
    public int FirstString { get; init; } = 12;
    public int SecondString { get; init; } = 16;
    public int ExternalResource { get; init; } = 12;
    public int ExternalResourceSize { get; init; } = 20;
    public int ExternalData { get; init; } = 20;
    public int ExternalDataSize { get; init; } = 28;

    public uint ResourceSlot { get; init; } = 40;
    public uint ResourceMethodRva { get; init; } = 0x32bbde0;
    public uint ResourceImplBack { get; init; } = 24;
    public uint ImplLength { get; init; } = 4;
    public uint ImplData { get; init; } = 12;
    public int SymbolSize { get; init; } = 16;
    public int SymbolDescription { get; init; } = 12;
    public int OddballSize { get; init; } = 28;
    public int OddballKind { get; init; } = 24;

    public int FirstNonStringType { get; init; } = 64;
    public int SymbolType { get; init; } = 64;
    public int OddballType { get; init; } = 67;
    public int FixedArrayType { get; init; } = 116;
    public int GlobalDictionaryType { get; init; } = 119;
    public int NameDictionaryType { get; init; } = 120;
    public int ContextType { get; init; } = 142;
    public int PropertyCellType { get; init; } = 169;
    public int GlobalType { get; init; } = 177;
    public int GlobalProxyType { get; init; } = 178;
    public int WrapperType { get; init; } = 1056;
    public int ObjectType { get; init; } = 1057;
    public int ArrayType { get; init; } = 1059;
    public int AdditionalReceiverType { get; init; } = 1092;

    // V8 8.3 bit fields in the instance type, map flags and untagged property details.
    internal enum StringForm
    {
        Sequential = 0,
        Cons = 1,
        External = 2,
        Thin = 5,
    }

    internal static StringForm Representation(int type) => (StringForm)(type & 7);

    internal static bool IsOneByteString(int type) => (type & 8) != 0;

    internal static bool IsUncachedExternal(int type) => (type & 16) != 0;

    internal static bool HasDictionaryProperties(uint flags) => (flags & (1u << 21)) != 0;

    internal static int OwnDescriptorCount(uint flags) => (int)((flags >> 10) & 1023);

    internal static bool IsAccessor(uint details) => (details & 1) != 0;

    internal static bool IsField(uint details) => (details & 2) == 0;

    internal static bool IsUnboxedDouble(uint details) => ((details >> 6) & 7) == 2;

    internal static int FieldIndex(uint details) => (int)(details >> 19);

    public bool IsReceiver(int type) =>
        type == WrapperType
        || type == ObjectType
        || type == AdditionalReceiverType
        || type == GlobalType
        || type == GlobalProxyType;
}
