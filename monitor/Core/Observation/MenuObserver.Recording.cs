using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed partial class MenuObserver
{
    public sealed record RecordingTarget(GameProcess Game, long Generation, long Connection, long Activation);

    public RecordingTarget? CurrentRecordingTarget
    {
        get
        {
            lock (gate)
                return
                    connected
                    && lifetime != null
                    && !disposed
                    && (
                        state.CanReadRecording
                        || state.Snapshot is { Phase: MenuPhase.Playing, RecordingKey.Length: > 0 }
                            && players.Snapshot.ObservedUtc == null
                    )
                    && observedGame is { } current
                    && current.Generation == observationGeneration
                    ? new(current.Game, current.Generation, connectionGeneration, identityActivationGeneration)
                    : null;
        }
    }

    public bool RecoverRecording(
        RecordingTarget target,
        ActiveRecording recording,
        IReadOnlyCollection<LobbyVisit> visits,
        IReadOnlyList<PostGameSession>? history = null
    )
    {
        lock (gate)
        {
            if (target != CurrentRecordingTarget)
                return false;
            var setup = recording.Setup;
            var menu = state.Snapshot;
            if (
                menu.LobbyStay == 0
                && visits.Any(v =>
                    v.Recovery is { } prior
                    && prior.Pid == target.Game.Pid
                    && prior.ProcessStartedTicks == target.Game.StartedTicks
                    && prior.RecordingKey == setup.Key
                    && (v.ObservedEndUtc != null || v.ReplayId.Length > 0)
                )
            )
                return false;
            string roster = setup.CompleteRoster ? VisitRecovery.RosterKey(setup.Players) : "";
            if (
                menu.RecordingKey.Length > 0 && menu.RecordingKey != setup.Key
                || menu.LobbyName.Length > 0 && menu.LobbyName != setup.LobbyName
                || menu.Host.Length > 0
                    && !HostMatches(setup.Map.Host, menu.Host)
                    && !HostMatches(menu.Host, setup.Map.Host)
                || !CompatibleRecordingMap(menu.MapFile, menu.LobbySha1, setup.Map)
                || players.Snapshot.RosterKey.Length > 0 && players.Snapshot.RosterKey != roster
            )
                return false;

            var now = DateTimeOffset.UtcNow;
            var saved =
                menu.LobbyStay == 0 || players.Snapshot.ObservedUtc == null
                    ? FindRecordingVisit(target.Game, recording, roster, visits)
                    : null;
            state.AttachRecording(setup, saved, now);
            var earlier = saved?.Recovery is { ActiveSessionId.Length: > 0 } prior
                ? history?.FirstOrDefault(s =>
                    s.Id == prior.ActiveSessionId
                    && s.Scoreboard != null
                    && VisitRecovery.RosterKey(s.Players) == roster
                )
                : null;
            if (players.Snapshot.Players.Count == 0)
            {
                var people = setup
                    .Players.Select(p =>
                        string.Equals(p.Name, saved?.Recovery?.SelfTag, StringComparison.OrdinalIgnoreCase)
                            ? p with
                            {
                                IsSelf = true,
                            }
                            : p
                    )
                    .ToArray();
                players.Recover(
                    people,
                    state.Snapshot,
                    connectionGeneration,
                    now,
                    setup.CompleteRoster,
                    setup.OpenSlots
                );
            }
            if (postGame.Active == null && setup.CompleteRoster)
                postGame.Recover(state.Snapshot, players.Snapshot, target.Generation, now, saved, earlier);
            else if (postGame.Active != null)
                postGame.Observe(state.Snapshot.Phase, players.Snapshot, target.Generation, now, state.Snapshot);
            scoreboardSessionId = postGame.Active?.Id;
            scoreSessionId = null;
            identityActivationGeneration++;
            menuConfirmedUntil = 0;
            PublishLobbyObservation(now);
        }
        CancelInvalidIdentityRead();
        return true;
    }

    static bool CompatibleRecordingMap(string file, string sha1, MapCandidate map) =>
        sha1.Length > 0
            ? sha1.Equals(map.Sha1, StringComparison.OrdinalIgnoreCase)
            : file.Length == 0 || MapFileNames.SameRelease(file, map.Path);

    internal static LobbyVisit? FindRecordingVisit(
        GameProcess game,
        ActiveRecording recording,
        string roster,
        IEnumerable<LobbyVisit> visits
    )
    {
        var setup = recording.Setup;
        bool Matches(LobbyVisit visit)
        {
            if (
                visit.Recovery is not { } prior
                || prior.Pid != game.Pid
                || prior.ProcessStartedTicks != game.StartedTicks
                || !visit.WasJoined
                || visit.ReplayId.Length > 0
                || visit.ObservedEndUtc != null
                || visit.LobbyName != setup.LobbyName
                || !CompatibleRecordingMap(visit.MapFile, visit.Sha1, setup.Map)
                || visit.Host.Length > 0
                    && !HostMatches(setup.Map.Host, visit.Host)
                    && !HostMatches(visit.Host, setup.Map.Host)
            )
                return false;
            if (prior.RecordingKey.Length != 0)
                return prior.RecordingKey == setup.Key;
            if (visit.MapFile.Length == 0 && visit.Sha1.Length == 0 || roster.Length == 0 || prior.Roster != roster)
                return false;
            var gap =
                recording.Created
                - (prior.SessionStartedUtc ?? visit.ObservedStartUtc ?? prior.LastSeenInLobbyUtc ?? visit.SeenUtc);
            return gap >= -TimeSpan.FromMinutes(2)
                && gap <= (visit.ObservedStartUtc != null ? TimeSpan.FromMinutes(2) : TimeSpan.FromMinutes(30));
        }
        var matches = visits.Where(Matches).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
