namespace LobbyWatch;

/// <summary>
/// Names that come from Warcraft (map names above all) can carry the game's
/// inline markup: <c>|cAARRGGBB</c> starts a colour, <c>|r</c> ends it and
/// <c>|n</c> is a line break. The game draws these; everything else shows them
/// as stray characters, e.g. <c>Legion TD |cffFFcc0011.4c-hf9 Team OZE|r</c>.
/// <para>
/// The raw text stays the identity (lobbies and listings are matched by it), so
/// it is not altered where it is read. It is cleaned where it is shown, and
/// this is the one implementation of that.
/// </para>
/// </summary>
public static class GameText
{
    public static string Plain(string? text) => Wc3.SimpleApi.WarcraftText.Plain(text);
}
