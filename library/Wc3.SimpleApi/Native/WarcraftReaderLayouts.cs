namespace Wc3.SimpleApi;

// Each supported executable must explicitly choose its reader layouts. The
// desktop-only scoreboard adds its member in LegionScoreboardLayout.cs.
internal abstract partial class WarcraftReaderLayouts
{
    internal abstract NativeMenuLayout Menu { get; }
    internal abstract NativeListingLayout Listings { get; }
    internal abstract CefBuildLayout Renderer { get; }
}

internal sealed partial class Warcraft24371Layouts : WarcraftReaderLayouts
{
    internal static readonly Warcraft24371Layouts Instance = new();

    private Warcraft24371Layouts() { }

    internal override NativeMenuLayout Menu { get; } = new();
    internal override NativeListingLayout Listings { get; } = new();
    internal override CefBuildLayout Renderer => CefBuildLayout.Blizzard83;
}

// The session and listing readers share the menu root and its embedded manager.
internal sealed record NativeMenuLayout
{
    public uint RootRva { get; init; } = 0xdd4b300;
    public uint ManagerOffset { get; init; } = 0x6f0;
    public uint TokenOffset { get; init; } = 0x48;
    public uint VTableRva { get; init; } = 0x2814cb8;
    public uint SecondVTableRva { get; init; } = 0x2814cd8;
    public uint ThirdVTableRva { get; init; } = 0x2814d78;
    public int SecondVTable { get; init; } = 8;
    public int ThirdVTable { get; init; } = 16;
    public int Owner { get; init; } = 24;
    public int ManagerHeaderSize { get; init; } = 32;
}
