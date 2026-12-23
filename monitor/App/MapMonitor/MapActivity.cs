using LobbyWatch;
using Wc3.SimpleApi;

internal enum MapActivityKind
{
    None,
    Highlight,
    Lobby,
    Match,
    Files,
    CreateGame,
}

// A handle is a file observation, never evidence of a selected or played map.
// Only a matching UI/lobby context can make it current. No filesystem/process I/O.
internal sealed record MapActivity(
    MapActivityKind Kind,
    string Key,
    string MapFile,
    string Title,
    string IdleText,
    string Cue,
    bool CanObserve,
    bool Paused
)
{
    public string LobbyName { get; init; } = "";
    public string MapName { get; init; } = "";
    public string Host { get; init; } = "";
    public string AdvertisedSha1 { get; init; } = "";

    /// <summary>
    /// The lobby never settled, so <see cref="MapFile"/> is still the host's file name
    /// and not a file the game said it is using. A file under that name is a namesake:
    /// it can be the lobby's map only by its hash, and differing proves nothing.
    /// </summary>
    public bool HostNamed { get; init; }

    public bool Accepts(string path, string root) =>
        Kind == MapActivityKind.Files
        || Kind
            is MapActivityKind.CreateGame
                or MapActivityKind.Highlight
                or MapActivityKind.Lobby
                or MapActivityKind.Match
            && MapPathMatches(path, MapFile, root);

    public bool Contains(MapRow row, string root) =>
        Key.Length > 0
        && row.ActivityKey == Key
        && (
            Accepts(row.Path, root)
            || Kind is (MapActivityKind.Highlight or MapActivityKind.Lobby or MapActivityKind.Match)
                && AdvertisedSha1.Length == 40
                && row.BoundSha1 == AdvertisedSha1
                && row.BoundSha256.Length == 64
                && row.DetailsHash == row.BoundSha256
                && LocalMapPaths.IsCandidate(row.Path, root)
        );

    // A second idle process check cannot change these rows. The transition
    // out of a game and any in-flight verification still need reconciliation.
    public bool HistoryIsIdle(IEnumerable<MapRow> rows) =>
        Kind == MapActivityKind.None
        && !CanObserve
        && !Paused
        && rows.All(row =>
            row.ActivityKey.Length == 0
            && !MapFileObservation.TracksOpenFile(row.Observation)
            && row.VerificationState
                is MapVerificationState.None
                    or MapVerificationState.Paused
                    or MapVerificationState.AwaitingObservation
        );

    public bool Reconcile(MapRow row, string root, bool sourceEnabled)
    {
        if (row.ActivityKey.Length == 0 && !MapFileObservation.TracksOpenFile(row.Observation))
            return false;
        if (!sourceEnabled || !Contains(row, root))
        {
            row.EndActivity();
            return true;
        }
        if (!CanObserve)
            row.PauseObservation();
        return false;
    }

    internal static bool MapPathMatches(string local, string advertised, string root)
    {
        local = local.Replace('/', '\\');
        if (local.StartsWith(@"\\?\", StringComparison.Ordinal))
            local = local[4..];
        return string.Equals(local, LocalMapPaths.Resolve(advertised, root), StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class MapActivityTracker
{
    public const string CreateCaption = "SELECTED ON WARCRAFT'S CREATE GAME SCREEN";
    public const string LocalCue = "Local file";
    public const string CreateCue = "Create Game screen · " + LocalCue;
    public const string WaitingForLobby = "Waiting for lobby details";
    MapActivity? lobby;
    long observation = -1,
        connection = -1,
        sequence,
        stay = -1;
    DateTimeOffset staySince;
    MapActivityKind previous;

    public MapActivity Update(MenuActivityView view, Settings settings, DateTimeOffset now)
    {
        var menu = view.Menu;
        bool enabled = settings.MonitoringEnabled && settings.Observation.OpenMapDetectionEnabled;
        MapActivity None(string body, string cue, string title = "")
        {
            lobby = null;
            previous = MapActivityKind.None;
            return new(MapActivityKind.None, "", "", title, body, cue, false, false);
        }
        if (!settings.MonitoringEnabled)
            return None("Monitoring paused", "");
        if (
            settings.MenuDetectionEnabled
            && settings.Observation.MenuTransport != MenuTransportKind.Disabled
            && settings.Observation.FollowHighlightedLobby
            && view.Connected
            && menu.Phase == MenuPhase.Browser
            && !menu.Countdown
            && view.Highlight.CreateGameOpen
        )
        {
            lobby = null;
            previous = MapActivityKind.CreateGame;
            if (
                view.Highlight.LocalMap is not { } file
                || LocalMapPaths.ResolveSelectedFile(file.Folder, file.FileName, settings.MapsFolder) is not { } path
            )
                return None("No active selection", "Select a map", "Create Game");
            return new(
                MapActivityKind.CreateGame,
                $"create:{view.ObservationGeneration}:{view.ConnectionGeneration}:{view.Highlight.LocalMapRevision}:{path}",
                path,
                file.FileName,
                "Hashing selected file…",
                CreateCue,
                true,
                false
            );
        }
        if (!settings.Observation.OpenMapDetectionEnabled)
            return None("Local map checks off", menu.Label);
        if (!settings.MenuDetectionEnabled || settings.Observation.MenuTransport == MenuTransportKind.Disabled)
        {
            lobby = null;
            previous = MapActivityKind.Files;
            return new(
                MapActivityKind.Files,
                "files",
                "",
                "Open map files",
                "No open map files",
                "File monitoring",
                enabled,
                false
            );
        }
        if (observation != view.ObservationGeneration)
        {
            lobby = null;
            previous = MapActivityKind.None;
            observation = view.ObservationGeneration;
        }
        if (menu.Phase == MenuPhase.Browser && view.Connected)
        {
            lobby = null;
            previous = MapActivityKind.Highlight;
            var selected = view.Highlight.Selection;
            if (!settings.Observation.FollowHighlightedLobby)
                return None("Highlight following off", "Custom-game list");
            if (selected == null || SelectionBinding.Current(selected, [selected.Listing], now) == null)
                return None("No active selection", "Select a lobby", "Custom Games");
            var row = selected.Listing;
            var bound = SelectionBinding.Advertisement(
                selected,
                view.Highlight.Association is { } association ? [association] : [],
                now
            );
            return new(
                MapActivityKind.Highlight,
                $"selection:{observation}:{view.ConnectionGeneration}:{row.ConnectionId}:{row.Generation}:{row.Id}:{bound?.Sha1}",
                row.MapFile,
                row.Name,
                "Waiting for local map",
                "Selected lobby",
                enabled,
                false
            )
            {
                LobbyName = row.Name,
                Host = row.Host,
                MapName = row.MapName,
                AdvertisedSha1 =
                    bound?.Sha1 is { Length: 40 } sha && sha.All(char.IsAsciiHexDigit) ? sha.ToLowerInvariant() : "",
            };
        }
        if (menu.Phase == MenuPhase.Lobby && view.Connected)
        {
            bool newStay =
                previous != MapActivityKind.Lobby || stay != menu.LobbyStay || connection != view.ConnectionGeneration;
            if (newStay)
            {
                stay = menu.LobbyStay;
                staySince = now;
            }
            // The host's filename may point to an unrelated local map. Wait for the
            // settled lobby to supply the saved path. The deadline lets checks resume
            // even when Warcraft never sends a roster.
            bool provisional = menu.LobbyPending && now >= staySince && now - staySince <= MenuSnapshot.SettleLimit;
            string mapFile = provisional ? "" : menu.MapFile;
            bool hostNamed = menu.HostFileOnly || menu.LobbyPending && !provisional;
            // A new key is a new file check: it is taken when the lobby, its
            // settled map path or its advertised hash changes, and for nothing else.
            if (
                newStay
                || lobby?.MapFile != mapFile
                || lobby?.LobbyName != menu.LobbyName
                || lobby?.AdvertisedSha1 != menu.LobbySha1
                || lobby?.HostNamed != hostNamed
            )
                lobby = new(
                    MapActivityKind.Lobby,
                    $"lobby:{observation}:{++sequence}",
                    mapFile,
                    menu.MapName,
                    "Waiting for local map",
                    "Lobby",
                    enabled && !menu.Countdown && mapFile.Length > 0,
                    menu.Countdown
                )
                {
                    LobbyName = menu.LobbyName,
                    Host = menu.Host,
                    MapName = menu.MapName,
                    AdvertisedSha1 = menu.LobbySha1,
                };
            lobby = lobby! with
            {
                LobbyName = menu.LobbyName,
                Host = menu.Host,
                MapName = menu.MapName,
                HostNamed = hostNamed,
            };
            connection = view.ConnectionGeneration;
            previous = MapActivityKind.Lobby;
            string idleText = "Waiting for local map";
            if (menu.Countdown)
                idleText = "No local map result";
            else if (provisional)
                idleText = WaitingForLobby;
            return lobby! with
            {
                CanObserve = enabled && !menu.Countdown && mapFile.Length > 0,
                Paused = menu.Countdown,
                Title = menu.LobbyName.Length > 0 ? menu.LobbyName : menu.MapName,
                IdleText = idleText,
                Cue = menu.Countdown ? "Lobby · Starting…" : "Lobby",
            };
        }
        if (menu.Phase is MenuPhase.Loading or MenuPhase.Playing)
        {
            previous = MapActivityKind.Match;
            if (
                lobby != null
                && stay == menu.LobbyStay
                && lobby.MapFile == menu.MapFile
                && (
                    menu.LobbySha1.Length == 0
                    || lobby.AdvertisedSha1.Equals(menu.LobbySha1, StringComparison.OrdinalIgnoreCase)
                )
            )
                return lobby with
                {
                    Kind = MapActivityKind.Match,
                    CanObserve = false,
                    Paused = true,
                    IdleText = "No local map result",
                    Cue = menu.Label,
                };
            lobby = null;
            return new(
                MapActivityKind.None,
                "",
                "",
                menu.MapName.Length > 0 ? menu.MapName : "Warcraft III",
                "Map not verified before game",
                menu.Label,
                false,
                true
            );
        }
        return None(
            menu.Phase switch
            {
                MenuPhase.Results => "Game finished",
                MenuPhase.Menus => "No active map",
                _ => "Waiting for game state",
            },
            menu.Label
        );
    }
}

internal static class LocalActivityDisplay
{
    public static SelectedLobbyDisplay Create(
        MapActivity activity,
        IEnumerable<MapRow> rows,
        string root,
        Func<MapRow, EvidencePresentation> resolve,
        PresentationSettings settings
    )
    {
        var current = rows.Where(row =>
                activity.Contains(row, root)
                && row.Observation
                    is MapFileObservation.HeldOpen
                        or MapFileObservation.Paused
                        or MapFileObservation.Uncertain
                        or MapFileObservation.LocalFile
            )
            .Where(row => !row.LocalDiscovery || row.VerifiedActivityKey == activity.Key)
            .Where(row => !activity.Paused || row.DetailsHash.Length == 64)
            .Select(row => (Row: row, Display: resolve(row)))
            .OrderBy(item =>
                item.Display.Category switch
                {
                    MapDisplayCategory.KnownCheat => 0,
                    MapDisplayCategory.ReviewRequired => 1,
                    MapDisplayCategory.Unknown => 2,
                    _ => 3,
                }
            )
            .ToArray();
        if (current.Length == 0)
            return new(
                CompactMapStatus.SafeText(activity.Title.Length > 0 ? activity.Title : "Warcraft III", int.MaxValue),
                activity.IdleText,
                activity.Paused ? "Checks paused" : "",
                settings.Unknown.ColorRgb,
                false,
                activity.Paused && activity.Kind is MapActivityKind.Lobby or MapActivityKind.Match
                    ? "No local map result was captured for this lobby. File checks resume after gameplay.\nLobby map: "
                        + CompactMapStatus.SafeText(activity.MapFile)
                    : ""
            );
        var first = current[0];
        var compact = CompactMapStatus.From(first.Display, first.Row.HistoricalEvidence, first.Row.Flags);
        string cue = "";
        if (activity.Paused)
            cue = "Checks paused";
        else if (first.Row.VerificationState == MapVerificationState.Checking)
            cue = "Hashing…";
        else if (first.Row.HistoricalEvidence)
            cue = "Recheck queued";
        var details = new List<string> { first.Row.DetailsHeader() };
        if (activity.Kind == MapActivityKind.Files)
            details.Add("Open file. Selection unknown.");
        if (activity.Paused && first.Row.HistoricalEvidence)
            details.Add("Map file recheck after game");
        else if (activity.Paused && activity.Kind == MapActivityKind.Match)
            details.Add("Map checked in lobby");
        if (current.Length > 1)
            details.Add($"{current.Length - 1} other open files");
        return new(
            CompactMapStatus.SafeText(first.Row.Name, int.MaxValue),
            compact.Caption,
            cue,
            compact.ColorRgb,
            true,
            string.Join("\n", details)
        )
        {
            Category = first.Display.Category,
            ReputationKind = first.Display.ReputationKind,
            Unclassified = CompactMapStatus.Unclassified(first.Display),
            Flags = first.Row.Flags,
            Strong = compact.Strong,
            LocalPath = first.Row.Path,
            LocalSha256 = first.Row.DetailsHash,
            Historical = first.Row.HistoricalEvidence,
        };
    }
}
