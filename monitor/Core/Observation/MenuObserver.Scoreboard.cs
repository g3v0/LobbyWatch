using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed partial class MenuObserver
{
    string? scoreboardSessionId;
    string? pendingBoardSessionId;
    long? lastScoreboardRead;
    int scoreboardPollMilliseconds = ObservationSettings.DefaultScoreboardPollMilliseconds;
    IdentityReadCancellation? scoreboardRead;

    public int ScoreboardPollMilliseconds
    {
        get
        {
            lock (gate)
                return scoreboardPollMilliseconds;
        }
        set
        {
            lock (gate)
                scoreboardPollMilliseconds = Math.Clamp(
                    value,
                    ObservationSettings.MinPollMilliseconds,
                    ObservationSettings.MaxScoreboardPollMilliseconds
                );
        }
    }

    // Null keeps the timer asleep outside an eligible game, during a read, and after a complete board.
    public int? NextScoreboardPollMilliseconds
    {
        get
        {
            lock (gate)
                return ScoreboardDelayLocked();
        }
    }

    int? ScoreboardDelayLocked()
    {
        if (disposed || lifetime == null || scoreboardRead != null || !ScoreboardActiveLocked())
            return null;
        if (lastScoreboardRead is not long started)
            return 0;
        long elapsed = milliseconds() - started;
        return (int)Math.Max(0, scoreboardPollMilliseconds - elapsed);
    }

    bool ScoreboardActiveLocked()
    {
        if (!connected || state.Snapshot.Phase != MenuPhase.Playing)
            return false;
        if (observedGame?.Generation != observationGeneration)
            return false;

        var match = postGame.Active;
        if (match == null || match.Id != scoreboardSessionId)
            return false;

        // A full roster can still have an unfinished result or departure cell.
        int capturedRows = match.Scoreboard?.Rows.Count ?? 0;
        if (capturedRows >= ScoreboardPlayerCount(match) && pendingBoardSessionId != match.Id)
            return false;

        return LegionReplayMaps.VersionFor(match.MapSha1, match.MapFile) != null;
    }

    static int ScoreboardPlayerCount(PostGameSession match) =>
        match.Players.Count(player => !player.IsObserver && player.Identity != null);

    public Task<PostGameSession?> CaptureFinalScoreboardAsync() => CaptureFinalScoreboardAsync(null);

    internal async Task<PostGameSession?> CaptureFinalScoreboardAsync(
        Func<GameProcess, CancellationToken, IReadOnlyList<LegionScoreboardPlayer>>? read
    )
    {
        GameProcess game;
        string sessionId;
        IdentityReadCancellation attempt;
        lock (gate)
        {
            if (ScoreboardDelayLocked() != 0)
                return null;
            lastScoreboardRead = milliseconds();
            sessionId = scoreboardSessionId!;
            game = observedGame!.Value.Game;
            attempt = scoreboardRead = new(connectionGeneration, lifetime!.Token);
        }
        try
        {
            var failure = ObservationFailureReason.None;
            var values = await Task.Run(
                    () =>
                        read == null
                            ? LegionScoreboardReader.Read(game, attempt.Token, out failure)
                            : read(game, attempt.Token),
                    attempt.Token
                )
                .ConfigureAwait(false);
            lock (gate)
            {
                // Play may have ended or a different session may own the reader now.
                if (attempt.Token.IsCancellationRequested || attempt.Activation != connectionGeneration)
                    return null;
                if (!ReferenceEquals(scoreboardRead, attempt) || sessionId != scoreboardSessionId)
                    return null;
                if (!ScoreboardActiveLocked())
                    return null;

                if (values.Count == 0)
                {
                    RecordEmptyScoreboardLocked(failure);
                    return null;
                }
                return ApplyScoreboardLocked(postGame.Active!, values);
            }
        }
        catch (OperationCanceledException) when (attempt.Token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (gate)
                if (ReferenceEquals(scoreboardRead, attempt))
                    scoreboardRead = null;
            attempt.Release();
        }
    }

    void RecordEmptyScoreboardLocked(ObservationFailureReason failure)
    {
        if (postGame.Active!.BoardStatus == BoardCaptureStatus.Unidentified)
            return;
        var status = failure switch
        {
            ObservationFailureReason.UnsupportedBuild or ObservationFailureReason.BuildMismatch =>
                BoardCaptureStatus.UnsupportedBuild,
            ObservationFailureReason.None => BoardCaptureStatus.Polled,
            _ => BoardCaptureStatus.ReadFailed,
        };
        postGame.RecordBoardStatus(status);
    }

    PostGameSession? ApplyScoreboardLocked(PostGameSession match, IReadOnlyList<LegionScoreboardPlayer> players)
    {
        var capture = players as LegionScoreboardCapture;
        var table = capture?.Table;
        var rows = players.Select(player => LegionScoreboardRow.Observed(match.MapSha1, player, table)).ToArray();
        var updated = postGame.AttachScoreboard(DateTimeOffset.UtcNow, rows, table, out int identifiedRows);

        // Recheck an enriched table once. A partial reread cannot settle a missing player's cells.
        bool tableChanged = capture != null && updated != null;
        if (capture?.Unsettled == true || tableChanged || players.Any(HasPendingResult))
            pendingBoardSessionId = match.Id;
        else if (pendingBoardSessionId == match.Id && identifiedRows == ScoreboardPlayerCount(match))
            pendingBoardSessionId = null;

        return updated;

        static bool HasPendingResult(LegionScoreboardPlayer player) =>
            player.DepartureCellPending || !PlayerMatchResult.IsKnown(player.Result);
    }
}
