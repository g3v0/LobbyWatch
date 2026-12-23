using System.Globalization;
using System.Runtime.InteropServices;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed partial class Catalog
{
    void CreateHostHistory()
    {
        Execute(
            """
            CREATE TABLE IF NOT EXISTS hosted_lobbies (
                connection TEXT NOT NULL, listing INTEGER NOT NULL, generation INTEGER NOT NULL,
                host TEXT NOT NULL, first_seen INTEGER NOT NULL, fake INTEGER NOT NULL,
                PRIMARY KEY(connection, listing, generation)
            )
            """
        );
        // Upgrade each missing column independently so an interrupted migration can resume.
        // Keep attendance unknown for rows that only recorded a first sighting.
        var columns = Query("SELECT name FROM pragma_table_info('hosted_lobbies')");
        if (!columns.Contains("peak_players"))
            Execute("ALTER TABLE hosted_lobbies ADD COLUMN peak_players INTEGER NOT NULL DEFAULT 0");
        if (!columns.Contains("joins_seen"))
            Execute("ALTER TABLE hosted_lobbies ADD COLUMN joins_seen INTEGER NOT NULL DEFAULT 0");
        if (!columns.Contains("observed_seconds"))
            Execute("ALTER TABLE hosted_lobbies ADD COLUMN observed_seconds INTEGER NOT NULL DEFAULT 0");
        if (!columns.Contains("host_display"))
            Execute("ALTER TABLE hosted_lobbies ADD COLUMN host_display TEXT NOT NULL DEFAULT ''");
        if (!columns.Contains("evidence"))
            Execute("ALTER TABLE hosted_lobbies ADD COLUMN evidence TEXT NOT NULL DEFAULT ''");
        Execute(
            "CREATE INDEX IF NOT EXISTS hosted_by_attendance ON hosted_lobbies(host, first_seen, fake, peak_players)"
        );
        Execute("DROP INDEX IF EXISTS hosted_by_player");
    }

    internal ListingActivity ReadListingActivity(HostHistory.Key key)
    {
        lock (gate)
        {
            nint statement = Prepare(
                """
                SELECT observed_seconds, peak_players, joins_seen FROM hosted_lobbies
                WHERE connection = ? AND listing = ? AND generation = ?
                """,
                [
                    key.Connection,
                    key.Id.ToString(CultureInfo.InvariantCulture),
                    key.Generation.ToString(CultureInfo.InvariantCulture),
                ]
            );
            try
            {
                int status = sqlite3_step(statement);
                if (status == SqliteDone)
                    return default;
                if (status != SqliteRow)
                    Check(status);
                return new(
                    (int)sqlite3_column_int64(statement, 0),
                    (int)sqlite3_column_int64(statement, 1),
                    (int)sqlite3_column_int64(statement, 2)
                );
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
    }

    internal HostRecord ReadHostRecord(string key)
    {
        // Stream the covering index once, without materializing the host's
        // entire history or storing a second, possibly stale score.
        lock (gate)
            return HostRecord.FromListings(Listings());

        IEnumerable<(long, bool, bool)> Listings()
        {
            nint statement = Prepare(
                "SELECT first_seen, fake, peak_players FROM hosted_lobbies WHERE host = ? ORDER BY first_seen",
                [key]
            );
            try
            {
                int status;
                while ((status = sqlite3_step(statement)) == SqliteRow)
                    yield return (
                        sqlite3_column_int64(statement, 0),
                        sqlite3_column_int64(statement, 1) != 0,
                        sqlite3_column_int64(statement, 2) >= ListingActivity.MinimumPlayers
                    );
                if (status != SqliteDone)
                    Check(status);
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
    }

    // Each run of adjacent index entries feeds the same session counter as
    // the overlay. Keep one summary per account, never a list of all lobbies.
    internal Dictionary<string, HostProfile> ReadHostProfiles(string? key = null)
    {
        lock (gate)
        {
            const string columns = "SELECT host, first_seen, fake, peak_players, host_display FROM hosted_lobbies";
            nint statement =
                key == null
                    ? Prepare(columns + " ORDER BY host, first_seen", [])
                    : Prepare(columns + " WHERE host = ? ORDER BY first_seen", [key]);
            try
            {
                var profiles = new Dictionary<string, HostProfile>();
                string Text(int index) => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, index)) ?? "";
                string? NextHost()
                {
                    int status = sqlite3_step(statement);
                    if (status == SqliteDone)
                        return null;
                    if (status != SqliteRow)
                        Check(status);
                    return Text(0);
                }
                string? next = NextHost();
                while (next is { } host)
                {
                    string display = "";
                    DateTimeOffset? first = null,
                        lastFake = null,
                        lastLegit = null;
                    IEnumerable<(long, bool, bool)> Listings()
                    {
                        while (next == host)
                        {
                            long ticks = sqlite3_column_int64(statement, 1);
                            bool fake = sqlite3_column_int64(statement, 2) != 0;
                            bool attended = sqlite3_column_int64(statement, 3) >= ListingActivity.MinimumPlayers;
                            string spelling = Text(4);
                            next = NextHost();
                            if (ticks < 0 || ticks > DateTimeOffset.MaxValue.Ticks)
                                continue;
                            if (spelling.Length > 0)
                                display = spelling;
                            var seen = new DateTimeOffset(ticks, TimeSpan.Zero);
                            first ??= seen;
                            if (fake)
                                lastFake = seen;
                            else
                                lastLegit = seen;
                            yield return (ticks, fake, attended);
                        }
                    }
                    var record = HostRecord.FromListings(Listings());
                    // Older versions stored only the case-insensitive full key.
                    if (display.Length == 0 && host.StartsWith("battlenet:", StringComparison.Ordinal))
                        display = host["battlenet:".Length..];
                    if (first.HasValue && BattleTag.TryParse(display, out var tag) && tag?.Key == host)
                        profiles.Add(host, new(tag, record, first.Value, lastFake, lastLegit));
                }
                return profiles;
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
    }

    internal List<(long Row, string Host, bool Fake, string Evidence)> HostEvidence(long after, int count)
    {
        lock (gate)
        {
            List<(long, string, bool, string)> rows = [];
            nint statement = Prepare(
                """
                SELECT rowid, host, fake, evidence FROM hosted_lobbies
                WHERE rowid > ? AND length(evidence) BETWEEN 1 AND 16384 ORDER BY rowid LIMIT ?
                """,
                [after.ToString(CultureInfo.InvariantCulture), count.ToString(CultureInfo.InvariantCulture)]
            );
            try
            {
                int status;
                while ((status = sqlite3_step(statement)) == SqliteRow)
                    rows.Add(
                        (
                            sqlite3_column_int64(statement, 0),
                            Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 1)) ?? "",
                            sqlite3_column_int64(statement, 2) != 0,
                            Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 3)) ?? ""
                        )
                    );
                if (status != SqliteDone)
                    Check(status);
                return rows;
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
    }

    internal void CorrectHostVote(long row, string evidence, bool? fake)
    {
        // Do not replace a newer observation or revive a withdrawn conflict.
        string id = row.ToString(CultureInfo.InvariantCulture);
        if (fake == null)
            ExecuteStatement("DELETE FROM hosted_lobbies WHERE rowid = ? AND evidence = ?", [id, evidence], false);
        else
            ExecuteStatement(
                "UPDATE hosted_lobbies SET fake = ? WHERE rowid = ? AND evidence = ?",
                [fake.Value ? "1" : "0", id, evidence],
                false
            );
    }

    internal void UpdateHostRecords(List<HostHistory.Vote> changes)
    {
        lock (gate)
        {
            ExecuteStatement("SAVEPOINT host_history", [], false);
            try
            {
                foreach (var vote in changes)
                {
                    var key = vote.Lobby;
                    string id = key.Id.ToString(CultureInfo.InvariantCulture),
                        generation = key.Generation.ToString(CultureInfo.InvariantCulture);
                    if (vote.Fake is { } fake)
                        ExecuteStatement(
                            """
                            INSERT INTO hosted_lobbies(connection, listing, generation, host, first_seen, fake, observed_seconds, peak_players, joins_seen, host_display, evidence)
                            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
                            ON CONFLICT(connection, listing, generation) DO UPDATE SET
                                evidence = excluded.evidence, host = excluded.host, host_display = excluded.host_display, first_seen = excluded.first_seen, fake = excluded.fake,
                                observed_seconds = max(observed_seconds, excluded.observed_seconds),
                                peak_players = max(peak_players, excluded.peak_players),
                                joins_seen = max(joins_seen, excluded.joins_seen)
                            """,
                            [
                                key.Connection,
                                id,
                                generation,
                                vote.Host,
                                vote.FirstSeen.ToString(CultureInfo.InvariantCulture),
                                fake ? "1" : "0",
                                vote.Activity.ObservedSeconds.ToString(CultureInfo.InvariantCulture),
                                vote.Activity.PeakPlayers.ToString(CultureInfo.InvariantCulture),
                                vote.Activity.Joins.ToString(CultureInfo.InvariantCulture),
                                vote.Display,
                                vote.Evidence,
                            ],
                            false
                        );
                    else
                        ExecuteStatement(
                            "DELETE FROM hosted_lobbies WHERE connection = ? AND listing = ? AND generation = ?",
                            [key.Connection, id, generation],
                            false
                        );
                }
                ExecuteStatement("RELEASE host_history", [], false);
            }
            catch
            {
                RollBackSavepoint("host_history");
                throw;
            }
        }
    }
}
