using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    sealed record CurrentMapEvidence(
        MenuPhase Phase,
        MapIdentityReport Report,
        string MapName = "",
        string Host = "",
        SelectedListingEvidence? BeforeJoin = null
    )
    {
        public bool Joined => Phase is MenuPhase.Lobby or MenuPhase.Loading or MenuPhase.Playing;
        public bool Playing => Phase == MenuPhase.Playing;
        public string Activity =>
            Phase switch
            {
                MenuPhase.Browser => "Highlighted in the game list · not joined",
                MenuPhase.Lobby => "In the lobby",
                MenuPhase.Loading => "Loading the game",
                MenuPhase.Playing => "In the game",
                _ => "",
            };
    }

    CurrentMapEvidence currentEvidence = new(MenuPhase.Unknown, MapIdentityReport.Empty);

    CurrentMapEvidence ResolveCurrentEvidence(
        MenuActivityView view,
        MapActivity activity,
        SelectedLobbyDisplay display,
        bool inLobby,
        SelectedListingEvidence? beforeJoin,
        DateTimeOffset now
    )
    {
        static string Sha1OrEmpty(string? hash) => hash is { Length: 40 } && hash.All(char.IsAsciiHexDigit) ? hash : "";
        var menu = view.Menu;
        if (menu.Phase == MenuPhase.Browser)
        {
            if (
                showingCreateGame
                || !display.Browsing
                || !display.Current
                || view.Highlight.Selection is not { } selection
            )
                return new(menu.Phase, MapIdentityReport.Empty);
            var listing = selection.Listing;
            var advertisement =
                view.Highlight.HashReadingEnabled && view.Highlight.Association is { } association
                    ? SelectionBinding.Advertisement(selection, [association], now)
                    : null;
            string advertised = Sha1OrEmpty(advertisement?.Sha1);
            if (listing.MapFile.Length == 0 && advertised.Length == 0)
                return new(menu.Phase, MapIdentityReport.Empty);
            var files = CurrentFiles(listing.MapFile, advertised, null, listing.MapName);
            return new(menu.Phase, files, listing.MapName, listing.Host);
        }

        string sha1 = Sha1OrEmpty(
            menu.LobbySha1.Length == 0 && activity.Kind == MapActivityKind.Match
                ? activity.AdvertisedSha1
                : menu.LobbySha1
        );
        bool fromRecording = sha1.Length == 0 && menu.RecordingSha1.Length == 40;
        if (fromRecording)
            sha1 = menu.RecordingSha1;
        var selectionBeforeJoin = sha1.Length == 0 ? beforeJoin : null;
        if (
            !settings.MonitoringEnabled
            || !inLobby
            || menu.LobbyPending
            || sha1.Length == 0 && (!view.Connected || menu.MapFile.Length == 0)
        )
            return new(menu.Phase, MapIdentityReport.Empty, BeforeJoin: selectionBeforeJoin);

        string mapName = Prefer(menu.MapName, activity.MapName);
        var observed = view.Connected ? CheckedLobbyFile(activity) : null;
        if (
            observed == null
            && view.Connected
            && menu.ResumedVisitId.Length > 0
            && visits.Find(menu.ResumedVisitId) is { } resumed
        )
            observed = ObservedVisitFile(resumed);
        var report = currentFiles.Get(this, menu.MapFile, sha1, observed, mapName, fromRecording);
        if (report.FileInUse != null)
            visits.RecordCheckedFile(view, report);
        return new(menu.Phase, report, mapName, Prefer(menu.Host, activity.Host), selectionBeforeJoin);
    }

    FileFingerprint? VerifiedSelectionFile(string path, string key) =>
        maps.TryGetValue(path, out var row)
        && row.VerifiedForActivity(key)
        && fingerprints.TryGetValue(path, out var file)
        && file.Sha256 == row.Hash
            ? file
            : null;
}
