using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record PlayerRosterSnapshot(
    long Revision,
    long Connection,
    long Lobby,
    string MapFile,
    DateTimeOffset? ObservedUtc,
    bool Frozen,
    IReadOnlyList<LobbyPlayer> Players
)
{
    public static PlayerRosterSnapshot Empty { get; } = new(0, 0, 0, "", null, false, Array.Empty<LobbyPlayer>());
    public string RosterKey { get; init; } = "";
    public IReadOnlyList<OpenPlayerSlot> OpenSlots { get; init; } = [];
}

/// <summary>Called under the observer lock. No I/O, account history, or new gameplay reads.</summary>
public sealed class PlayerRoster
{
    long revision,
        lobby,
        stay;
    public PlayerRosterSnapshot Snapshot { get; private set; } = PlayerRosterSnapshot.Empty;

    /// <summary>The full frozen roster, including observers and games without a two-team match review.</summary>
    public IReadOnlyList<LobbyPlayer>? LastPlayed { get; private set; }
    IReadOnlyList<LobbyPlayer>? playing;
    public DateTimeOffset? FinishedUtc { get; private set; }

    public void Finish(DateTimeOffset now)
    {
        if (playing == null)
            return;
        LastPlayed = playing;
        FinishedUtc = now;
        playing = null;
    }

    public void Reset(long connection)
    {
        Snapshot = new(++revision, connection, ++lobby, "", null, false, Array.Empty<LobbyPlayer>());
    }

    public void Apply(string json, MenuSnapshot menu, long connection, DateTimeOffset now)
    {
        if (Snapshot.Connection != connection)
            Reset(connection);
        if (menu.Phase is MenuPhase.Loading or MenuPhase.Playing or MenuPhase.Results)
        {
            if (!Snapshot.Frozen)
                Snapshot = Snapshot with { Revision = ++revision, Frozen = true };
            if (menu.Phase == MenuPhase.Playing)
                playing = Snapshot.Players;
            if (menu.Phase == MenuPhase.Results)
            {
                if (playing == null && Snapshot.ObservedUtc is { } seen && (FinishedUtc == null || FinishedUtc < seen))
                    playing = Snapshot.Players;
                Finish(now);
            }
            return;
        }
        if (menu.GameExited || menu.Phase is MenuPhase.Browser or MenuPhase.Menus or MenuPhase.Lobby)
            Finish(now);
        if (menu.Phase != MenuPhase.Lobby)
        {
            if (Snapshot.ObservedUtc != null || Snapshot.Frozen)
                Reset(connection);
            return;
        }
        // Only an actual roster snapshot can replace the roster. A malformed
        // snapshot clears it rather than carrying an old player into a new lobby.
        if (!IsRosterMessage(json))
            return;
        if (!LobbyPlayers.TryParse(json, out var players, out var openSlots))
        {
            Reset(connection);
            return;
        }
        // The same people in the same lobby stay one roster when the game
        // reports another path for the lobby's map (a copy saved under a new name).
        if (Snapshot.ObservedUtc == null || Snapshot.Frozen || stay != menu.LobbyStay)
            lobby++;
        else if (
            Snapshot.MapFile == menu.MapFile
            && Snapshot.Players.SequenceEqual(players)
            && Snapshot.OpenSlots.SequenceEqual(openSlots)
        )
        {
            Snapshot = Snapshot with { ObservedUtc = now };
            return;
        }
        stay = menu.LobbyStay;
        Snapshot = new(++revision, connection, lobby, menu.MapFile, now, false, players)
        {
            RosterKey = VisitRecovery.RosterKey(players),
            OpenSlots = openSlots,
        };
    }

    internal void Recover(
        IReadOnlyList<LobbyPlayer> people,
        MenuSnapshot menu,
        long connection,
        DateTimeOffset now,
        bool complete,
        IReadOnlyList<OpenPlayerSlot> openSlots
    )
    {
        stay = menu.LobbyStay;
        Snapshot = new(++revision, connection, ++lobby, menu.MapFile, now, true, people)
        {
            RosterKey = complete ? VisitRecovery.RosterKey(people) : "",
            OpenSlots = openSlots,
        };
        if (menu.Phase == MenuPhase.Playing)
            playing = people;
    }

    static bool IsRosterMessage(string json)
    {
        if (json.Length > 2 * 1024 * 1024)
            return false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json, new() { MaxDepth = 32 });
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty(MenuMessage.TypeProperty, out var type)
                && type.ValueKind == System.Text.Json.JsonValueKind.String
                && type.GetString() == MenuMessageTypes.GameLobbySetup;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
