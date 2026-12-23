using LobbyWatch;

internal static class MapHistoryViewTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string why)
        {
            if (!value)
                throw new Exception(why);
            checks++;
        }
        string digest = new('a', 64),
            other = new('b', 64);
        var now = new DateTimeOffset(2026, 11, 18, 4, 52, 49, TimeSpan.Zero);
        MapRow Row(string path, string? hash = null)
        {
            var row = new MapRow
            {
                Path = path,
                Hash = hash ?? digest,
                Status = "Official release (Verified)",
                Seen = "2026-11-17 20:52:49",
                Identity = path,
            };
            row.AcceptVerification(now);
            return row;
        }
        var spaced = Row(@"C:\Maps\Legion TD 11.5-beta Team OZE.w3x");
        var underscored = Row(@"C:\Maps\Legion_TD_11.5-beta_Team_OZE.w3x");
        var original = Json.Write(new[] { spaced, underscored });
        var group = MapHistoryView.Build([spaced, underscored]).Single();
        Check(
            group.Locations.Count == 2 && !group.Name.Contains("locations") && group.LocationLabel == "",
            "Same content has one plainly named entry without location counts by default"
        );
        Check(
            MapHistoryView.Build([spaced, underscored], showLocationCount: true).Single().LocationLabel
                == "2 locations",
            "Location counts can be explicitly enabled"
        );
        Check(Json.Write(new[] { spaced, underscored }) == original, "Grouping leaves all per-path records unchanged");
        Check(group.Matches(" LEGION_TD ") && group.Matches("legion td"), "Either filename finds the entire group");
        Check(
            group.Matches(digest[..12]) && !group.Matches("missing-map"),
            "Digest filtering still works without unrelated matches"
        );
        Check(
            group.ContainsPath(@"\\?\c:\maps\LEGION_TD_11.5-beta_Team_OZE.w3x")
                && group.ContainsPath(spaced.Path.Replace('\\', '/')),
            "Alias selection handles Windows path prefixes, separators and case"
        );
        Check(
            !group.ContainsPath(@"C:\Elsewhere\Legion TD 11.5-beta Team OZE.w3x"),
            "A matching filename in another directory is not the same path"
        );
        Check(
            group.LocationDetails().Contains(spaced.Path)
                && group.LocationDetails().Contains(underscored.Path)
                && group.LocationDetails().Contains("File used for actions:"),
            "Details show all paths and identify the file used for actions"
        );
        Check(
            MapHistoryView.Build([underscored, spaced]).Single().Primary.Path == group.Primary.Path,
            "Input order cannot make the displayed filename flicker"
        );
        var upper = Row(@"C:\Maps\copy.w3x", digest.ToUpperInvariant());
        Check(MapHistoryView.Build([spaced, upper]).Count == 1, "SHA-256 hex case does not split identical content");
        Check(
            MapHistoryView.Build([spaced, Row(underscored.Path, other)]).Count == 2,
            "Different contents remain separate despite similar filenames"
        );
        var sameName = Row(@"D:\Maps\Legion TD 11.5-beta Team OZE.w3x", other);
        Check(
            MapHistoryView.Build([spaced, sameName]).Count == 2,
            "Identical names alone cannot merge different bytes"
        );
        var pending = Row(underscored.Path);
        pending.BeginVerification("download_changed", true);
        Check(
            MapHistoryView.Build([spaced, pending]).Count == 2,
            "A stale last-verified hash cannot hide a pending changed file"
        );
        Check(pending.Hash.Length == 0 && pending.RequiresFullHash, "Grouping never finishes or clears a file recheck");
        var unfamiliar = Row(underscored.Path);
        unfamiliar.Observation = "Unrecognized file observation";
        unfamiliar.BeginVerification("unrecognized_reason");
        var reloaded = Json.Read<MapRow>(Json.Write(unfamiliar));
        Check(
            reloaded.Observation == "Unrecognized file observation"
                && reloaded.VerificationReason == "unrecognized_reason",
            "File history can round-trip an unfamiliar observation label and reason code"
        );
        var historical = MapRow.RestoreHistory(Json.Write(reloaded))!;
        Check(
            historical.Observation == "Previously observed"
                && historical.VerificationReason == "unrecognized_reason"
                && historical.VerificationReasonText == "The current map file has not been verified."
                && MapHistoryView.Build([spaced, historical]).Count == 2,
            "An unfamiliar reason retains its path and generic explanation after restoring history"
        );
        var unverified = new MapRow { Path = underscored.Path };
        Check(
            MapHistoryView.Build([unverified, new MapRow { Path = spaced.Path }]).Count == 2,
            "Unverified paths stay separate"
        );
        var invalid = new MapRow { Path = underscored.Path, Hash = new('z', 64) };
        Check(
            MapHistoryView.Build([invalid, new MapRow { Path = spaced.Path, Hash = invalid.Hash }]).Count == 2,
            "A malformed digest is not a content key"
        );
        var issue = Row(underscored.Path);
        issue.AdvertisementMismatch = "Different advertised map";
        Check(MapHistoryView.Build([spaced, issue]).Count == 2, "A path-specific advertisement conflict stays visible");
        issue = Row(underscored.Path);
        issue.VerificationError = "Changed file";
        Check(MapHistoryView.Build([spaced, issue]).Count == 2, "A verification error stays separate");
        issue = Row(underscored.Path);
        issue.RequiresFullHash = true;
        Check(
            MapHistoryView.Build([spaced, issue]).Count == 2,
            "An invalidated full-hash requirement cannot join a completed group"
        );
        issue = Row(underscored.Path);
        issue.Status = "Known cheat (Verified)";
        Check(MapHistoryView.Build([spaced, issue]).Count == 2, "Conflicting saved verdicts cannot conceal a warning");
        var current = Row(underscored.Path);
        current.ActivityKey = "lobby:current";
        current.Observation = "Local map file";
        current.AcceptVerification(now);
        spaced.Seen = "2026-11-17 21:00:00";
        group = MapHistoryView.Build([spaced, current]).Single();
        Check(
            ReferenceEquals(group.Primary, current),
            "An active file is used for actions ahead of newer historical aliases"
        );
        Check(
            spaced.ActivityKey.Length == 0 && !spaced.VerifiedForActivity(current.ActivityKey),
            "Grouping never grants a live lobby binding to history"
        );
        var held = Row(@"C:\Maps\actually-open.w3x");
        held.ActivityKey = current.ActivityKey;
        held.Observation = "Held open by Warcraft III";
        held.AcceptVerification(now);
        Check(
            ReferenceEquals(MapHistoryView.Build([current, held]).Single().Primary, held),
            "A confirmed open file takes precedence over another discovery candidate"
        );
        current.EndActivity();
        Check(
            ReferenceEquals(MapHistoryView.Build([spaced, current]).Single().Primary, spaced),
            "History uses the most recently seen path when no file is active"
        );
        group = MapHistoryView.Build([spaced, current]).Single();
        string beforeDetails = group.LocationDetails();
        current.AcceptVerification(now.AddMinutes(5));
        Check(group.LocationDetails() != beforeDetails, "An alias verification-time change refreshes group details");
        current.Hash = other;
        current.AcceptVerification(now);
        Check(
            MapHistoryView.Build([spaced, current]).Count == 2,
            "A changed file splits back into its own content entry"
        );
        current.Hash = digest;
        current.AcceptVerification(now);
        var restored = new[] { spaced, current }.Select(row => MapRow.RestoreHistory(Json.Write(row))!).ToArray();
        Check(
            MapHistoryView.Build(restored).Count == 1 && restored.All(row => row.ActivityKey.Length == 0),
            "Restored history groups without restoring live evidence"
        );
        var newcomer = Row(@"C:\Maps\new-content.w3x", other);
        newcomer.Seen = "2026-11-18 00:00:00";
        Check(
            MapHistoryView.Build([current, spaced, newcomer])[0].Primary == newcomer,
            "Recent-map ordering uses the latest observation per content entry"
        );
        held.Observation = "Held open by Warcraft III";
        Check(
            MapHistoryView.Build([held, newcomer])[0].Primary == held,
            "The active map stays ahead of newer historical entries"
        );
        Check(MapHistoryView.Build([]).Count == 0, "Empty history stays empty");

        // Reproduce the user-visible sequence: discovery queues two previously
        // identical files, then completes their checks one at a time.
        var first = Row(spaced.Path);
        var second = Row(underscored.Path);
        var history = MapHistoryView.Build([first, second]);
        string stableKey = history.Single().Key,
            stableName = history.Single().Name;
        first.BeginVerification("local_map_discovered");
        second.BeginVerification("local_map_discovered");
        foreach (
            var stage in new[] { "queued", "checking first", "first complete", "checking second", "both complete" }
        )
        {
            if (stage == "checking first")
                first.StartVerification();
            if (stage == "first complete")
            {
                first.Hash = digest;
                first.Status = "Official release (Verified)";
                first.AcceptVerification(now);
            }
            if (stage == "checking second")
            {
                second.StartVerification();
                second.Seen = "2026-11-18 01:00:00";
            }
            if (stage == "both complete")
            {
                second.Hash = digest;
                second.Status = "Official release (Verified)";
                second.AcceptVerification(now);
            }
            history = MapHistoryView.Build([first, second], history);
            Check(
                history.Count == 1
                    && history[0].Key == stableKey
                    && history[0].Name == stableName
                    && history[0].Status == "Official release (Verified)",
                "Routine discovery keeps one stable history entry: " + stage
            );
            if (stage == "queued")
                Check(
                    first.Hash == "" && second.Hash == "" && !first.VerifiedForActivity("next-lobby"),
                    "Last-check presentation cannot grant current-lobby verification"
                );
        }
        var probe = new MapRow { Path = @"C:\Maps\A newly discovered alias.w3x", LocalDiscovery = true };
        probe.BeginVerification("local_map_discovered");
        history = MapHistoryView.Build([first, second, probe], history);
        Check(
            history.Count == 1 && history[0].Name == stableName && !history[0].ContainsPath(probe.Path),
            "Unverified discovery work is not published as another map or assumed to be an alias"
        );
        probe.FailVerification("File not found", true);
        Check(
            MapHistoryView.Build([first, second, probe], history).Count == 1,
            "A missing speculative path is not a second map detection"
        );
        probe.Hash = digest;
        probe.Status = first.Status;
        probe.AcceptVerification(now);
        history = MapHistoryView.Build([first, second, probe], history);
        Check(
            history.Count == 1 && history[0].Name == stableName && history[0].Locations.Count == 3,
            "A newly verified alias joins without renaming the existing entry"
        );
        second.BeginVerification("local_map_discovered");
        second.FailVerification("Access denied", true);
        Check(
            MapHistoryView.Build([first, second]).Count == 2,
            "A failed check on a previously verified file remains visible separately"
        );
        second.BeginVerification("file_metadata_changed", true);
        Check(
            MapHistoryView.Build([first, second]).Count == 2,
            "Real file changes invalidate history grouping immediately"
        );
        second.Hash = other;
        second.Status = "Known cheat (Verified)";
        second.AcceptVerification(now);
        Check(
            MapHistoryView.Build([first, second]).Count == 2,
            "Changed bytes and a cheat verdict cannot be concealed by a prior grouping"
        );
        Console.WriteLine($"{checks} map-history-view checks passed.");
    }
}
