using LobbyWatch;
using Wc3.SimpleApi;

internal static class BadgePresentationTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string name)
        {
            if (!ok)
                throw new Exception(name);
            checks++;
            Console.WriteLine("PASS " + name);
        }
        var now = DateTimeOffset.UtcNow;
        string sha1 = new('a', 40),
            sha256 = new('b', 64);
        var settings = new PresentationSettings();
        var cache = new AdvertisedVerdicts();
        var first = new AdvertisedMapReputation(sha1, []);
        var prior = cache.Get(first, settings);
        cache.Get(new(new string('c', 40), []), settings);
        Check(ReferenceEquals(prior, cache.Get(first, settings)), "A/B/A reuses the original digest verdict");
        Check(
            !ReferenceEquals(prior, cache.Get(new(sha1, []), settings)),
            "Changed evidence for the same digest replaces its cached verdict"
        );
        Check(
            !ReferenceEquals(prior, cache.Get(first, settings.DeepClone())),
            "New presentation preferences refresh the verdict label"
        );
        CheckVisibility(Check);
        KnownMapReputation Known(MapReputationKind kind) =>
            new(sha256, kind, kind.ToString(), "fixture", null, null, null, null, []);
        var verified = CompactMapStatus.From(
            PresentationPolicy.ForLocal(Known(MapReputationKind.OfficialRelease), sha256, settings)
        );
        Check(
            verified.Caption == "Official release (Verified)" && verified.Scope == "Local file",
            "official byte match has one verified verdict even when no cheat scan was run"
        );
        Check(
            !verified.Caption.Contains("Not checked") && !verified.Caption.Contains("guarantee"),
            "compact result contains no contradictory status or boilerplate"
        );
        var advertised = CompactMapStatus.From(
            PresentationPolicy.ForAdvertised(new(sha1, [Known(MapReputationKind.OfficialRelease)]), settings)
        );
        Check(
            advertised.Caption == "Official release (Advertised)"
                && advertised.ColorRgb == CompactMapStatus.Faded(verified.ColorRgb)
                && advertised.ColorRgb != verified.ColorRgb
                && !advertised.Strong
                && verified.Strong,
            "a release known only by its advertised hash is the faded form of the verified colour, and only the verified one is drawn solid"
        );
        var held = CompactMapStatus.From(
            PresentationPolicy.ForAdvertised(
                new(sha1, [Known(MapReputationKind.OfficialRelease)])
                {
                    Held = new("C:/Maps/any name at all.w3x", sha256, 1, 1, "id", sha1),
                },
                settings
            )
        );
        Check(
            held.Caption == "Official release (Verified)" && held.Strong && held.ColorRgb == verified.ColorRgb,
            "once a file with the advertised hash is on this computer the verdict is the verified one, whatever the file is called"
        );
        var otherBytes = CompactMapStatus.From(
            PresentationPolicy.ForAdvertised(
                new(sha1, [Known(MapReputationKind.OfficialRelease)])
                {
                    Held = new("C:/Maps/Map.w3x", new string('c', 64), 1, 1, "id", sha1),
                },
                settings
            )
        );
        Check(
            otherBytes.Caption == "Official release (Advertised)" && !otherBytes.Strong,
            "a held file that is not the known identity verifies nothing"
        );
        Check(
            !CompactMapStatus
                .From(PresentationPolicy.ForAdvertised(new(sha1, [Known(MapReputationKind.KnownCheat)]), settings))
                .Strong
                && CompactMapStatus
                    .From(PresentationPolicy.ForAdvertised(new(sha1, [Known(MapReputationKind.KnownCheat)]), settings))
                    .ColorRgb == settings.KnownCheat.ColorRgb,
            "an advertised cheat warning is never faded"
        );
        Check(
            CompactMapStatus.From(PresentationPolicy.ForAdvertised(new(sha1, []), settings)).Caption == "Unknown map",
            "unknown digest uses a single concise label"
        );
        Check(
            CompactMapStatus.From(PresentationPolicy.ForAdvertised(null, settings)).Caption == "Map hash unavailable",
            "Missing evidence is distinguishable from a checked digest with no classification"
        );
        Check(
            CompactMapStatus
                .From(PresentationPolicy.ForLocal(Known(MapReputationKind.NoKnownSignatureMatch), sha256, settings))
                .Caption == "No signature match",
            "completed negative scan gets its own result without being called verified clean"
        );
        Check(
            CompactMapStatus
                .From(PresentationPolicy.ForLocal(Known(MapReputationKind.ScanIncomplete), sha256, settings))
                .Caption == "Scan incomplete",
            "failed scan is not conflated with unscanned or verified source"
        );
        Check(
            CompactMapStatus
                .From(PresentationPolicy.ForLocal(Known(MapReputationKind.OfficialRelease), sha256, settings), true)
                .Caption == "Last check: Official release",
            "invalidated evidence names the last file check rather than implying an old release or lobby"
        );
        settings.KnownCheat.Label = "Hacked";
        Check(
            CompactMapStatus.From(PresentationPolicy.ForLocal(Known(MapReputationKind.KnownCheat), sha256, settings))
                is { Caption: "Hacked (Verified)", Strong: true },
            "custom cheat label retains verified-byte scope"
        );
        Check(
            CompactMapStatus.SafeText("A\u202eB\u2028C\u2029D\nE") == "ABCDE",
            "lobby text cannot inject bidi or extra lines into result cards"
        );
        settings.Trusted.Label = "Publisher match";
        Check(
            CompactMapStatus
                .From(PresentationPolicy.ForLocal(Known(MapReputationKind.OfficialRelease), sha256, settings))
                .Caption == "Publisher match (Verified)",
            "custom trusted labels preserve verified scope"
        );

        var row = new GameListing(
            7,
            "Lobby A",
            "Map",
            "Maps/Download/missing.w3x",
            "Host",
            1,
            8,
            30,
            now,
            now,
            "session",
            1
        );
        var candidate = new MapCandidate(row.MapFile, row.Host, sha1, "");
        var proof = new NativeListingProof(7, "session", 1, "fixture", 0x10000, 0x20000, candidate, now);
        var bound = new ListingAssociation(row, AssociationStatus.ListingIdBound, sha1, "fixture", now)
        {
            NativeBinding = proof,
        };
        var joinedMenu = new MenuSnapshot(MenuPhase.Lobby, MapName: row.MapName, MapFile: row.MapFile)
        {
            LobbyName = row.Name,
        };
        LobbyPlayer[] joinedPlayers = [new(0, 1, 0, "Host#1234", null, false, false, "", "")];
        Check(
            MenuObserver.JoinedListing(joinedMenu, joinedPlayers, [bound])?.Sha1 == sha1,
            "joined name, host and map recover the advertised digest"
        );
        Check(
            MenuObserver.JoinedListing(joinedMenu with { LobbyName = "Other" }, joinedPlayers, [bound]) == null
                && MenuObserver.JoinedListing(joinedMenu, joinedPlayers, [bound, bound]) == null,
            "same-map and ambiguous lobbies cannot inherit a digest"
        );
        var presenter = new SelectedLobbyPresenter();
        AdvertisedMapReputation Lookup(string hash) => new(hash, [Known(MapReputationKind.OfficialRelease)]);
        MenuSelectionView View(DateTimeOffset at, ListingAssociation? association) =>
            new(new(row with { LastSeenUtc = at }, at), association, "fixture", true);
        var initial = presenter.Update(View(now, bound), Lookup, settings, now);
        var warning = SelectedLobbyDisplay.Create(
            new(row, now),
            bound,
            h => new(h, [Known(MapReputationKind.KnownCheat)]),
            settings,
            "fixture",
            now
        );
        Check(
            warning.Body == "Hacked (Advertised)"
                && warning.MapName == "Map"
                && warning.HostName == "Host"
                && warning.Category == MapDisplayCategory.KnownCheat
                && warning.Color == settings.KnownCheat.ColorRgb,
            "known-cheat advertisement warns immediately without a local file"
        );
        foreach (
            var (flag, headline, qualifier) in new[]
            {
                (MapFlags.OfficialNameDifferentHash, "Hash verification failed!", "no matching official release"),
                (MapFlags.NotTheAdvertisedFile, "Wrong file in use", "not the lobby's advertised map"),
                (MapFlags.SameNameDifferentFile, "Same name, different file", "another copy is on this PC"),
            }
        )
            Check(
                MapFlagText.Headline(flag) == headline && MapFlagText.Qualifier(flag) == qualifier,
                $"short warning copy for {flag}"
            );
        var suspicious = SelectedLobbyDisplay
            .Create(new(row, now), null, Lookup, settings, "", now)
            .WithIdentityWarnings(MapFlags.OfficialNameDifferentHash | MapFlags.SameNameDifferentFile);
        Check(
            suspicious.Suspicious
                && suspicious.MapName == row.MapName
                && suspicious.HostName == row.Host
                && suspicious.Activity == "Waiting for hash"
                && MapFlagText.Each(suspicious.Flags).Count == 2,
            "highlight exposes independent status facts"
        );
        var notice = suspicious.Notification();
        Check(
            notice.Title == row.Name
                && notice
                    .Text.Split('\n')
                    .SequenceEqual([
                        CompactMapStatus.SuspiciousCaption,
                        MapFlagText.HashFailure,
                        "Waiting for hash",
                        "Map " + suspicious.MapName,
                        "Host " + suspicious.HostName,
                    ])
                && initial
                    .Notification()
                    .Text.Split('\n')
                    .SequenceEqual([
                        initial.Body,
                        initial.Activity,
                        "Map " + initial.MapName,
                        "Host " + initial.HostName,
                    ]),
            "notification has a title, verdict and at most one warning"
        );
        var missing = bound with
        {
            Status = AssociationStatus.Missing,
            NativeBinding = null,
            Sha1 = null,
            EvidenceUtc = null,
        };
        var icon = new ListingProofForDisplay();
        icon.Update(row, bound, now);
        var refreshed = row with { Players = 2, Ping = 42, LastSeenUtc = now.AddSeconds(8) };
        Check(
            icon.Update(row, missing, now.AddSeconds(3)) == bound
                && icon.Update(refreshed, missing with { Listing = refreshed }, now.AddSeconds(8.25)) == bound,
            "a row keeps its original proof across the five-second native retry and a player-count refresh"
        );
        Check(
            icon.Update(refreshed, missing with { Listing = refreshed }, now.AddSeconds(15.1)) == null,
            "a fresh listing cannot extend the hash lifetime"
        );
        foreach (
            var replacement in new[]
            {
                row with
                {
                    Name = "B",
                },
                row with
                {
                    MapName = "Other",
                },
                row with
                {
                    Host = "Other",
                },
                row with
                {
                    Generation = 2,
                },
                row with
                {
                    ConnectionId = "new",
                },
                row with
                {
                    MapFile = "Maps/other.w3x",
                },
            }
        )
        {
            icon.Update(row, bound, now);
            Check(
                icon.Update(replacement, missing with { Listing = replacement }, now) == null,
                "a change in row identity retires the icon proof"
            );
        }
        foreach (var status in new[] { AssociationStatus.Ambiguous, AssociationStatus.Candidate })
        {
            icon.Update(row, bound, now);
            Check(
                icon.Update(row, missing with { Status = status }, now) == null
                    && icon.Update(row, missing, now) == null,
                "a conflict or heuristic cannot revive a previous row verdict"
            );
        }
        var gap = presenter.Update(View(now.AddSeconds(1), missing), Lookup, settings, now.AddSeconds(1));
        Check(
            gap.Body == initial.Body && gap.Title == initial.Title && gap.Activity == "Refreshing",
            "brief hash refresh keeps the same verdict and lobby with a small refreshing cue"
        );
        var recovered = presenter.Update(View(now.AddSeconds(1.5), bound), Lookup, settings, now.AddSeconds(1.5));
        Check(
            recovered.Body == initial.Body && recovered.Activity == "Not on this PC yet",
            "hash recovery removes the refreshing cue without changing the verdict"
        );
        presenter.Update(View(now.AddSeconds(2), missing), Lookup, settings, now.AddSeconds(2));
        var expired = presenter.Update(View(now.AddSeconds(4.1), missing), Lookup, settings, now.AddSeconds(4.1));
        Check(
            expired.Body == "Map hash unavailable" && !expired.Details.Contains(sha1),
            "continuous failures cannot extend the two-second display grace"
        );
        presenter.Update(View(now, bound), Lookup, settings, now);
        var switched = new SelectedListing(row with { Id = 8, Name = "Lobby B" }, now.AddMilliseconds(100));
        var next = presenter.Update(new(switched, null, "", true), Lookup, settings, now.AddMilliseconds(100));
        Check(
            next.Title == "Lobby B" && next.Body == "Map hash unavailable" && !next.Details.Contains(sha1),
            "switching lobbies never carries over the earlier advertised verdict"
        );
        foreach (
            var replacement in new[]
            {
                row with
                {
                    Generation = 2,
                },
                row with
                {
                    ConnectionId = "new",
                },
                row with
                {
                    Host = "Other",
                },
                row with
                {
                    MapFile = "Maps/other.w3x",
                },
            }
        )
        {
            presenter.Update(View(now, bound), Lookup, settings, now);
            var result = presenter.Update(new(new(replacement, now), null, "", true), Lookup, settings, now);
            Check(
                result.Body == "Map hash unavailable" && !result.Details.Contains(sha1),
                "changed listing lifetime or identity invalidates retained presentation"
            );
        }
        presenter.Update(View(now, bound), Lookup, settings, now);
        var conflict = presenter.Update(
            View(now, bound with { Status = AssociationStatus.Ambiguous, NativeBinding = null, Sha1 = null }),
            Lookup,
            settings,
            now
        );
        Check(
            conflict.Body == "Conflicting map identities" && !conflict.Details.Contains(sha1),
            "conflicting evidence immediately discards the previous result"
        );
        Check(
            conflict.Category == MapDisplayCategory.ReviewRequired,
            "conflicting advertised identities retain a review warning without naming a particular cheat"
        );
        presenter.Update(View(now, bound), Lookup, settings, now);
        var gone = presenter.Update(new(null, null, "Playing", true), Lookup, settings, now);
        Check(
            !gone.Current && !gone.Details.Contains(sha1),
            "removal, disconnect or phase change cannot retain an advertised card"
        );
        presenter.Update(View(now, bound), Lookup, settings, now);
        var disabled = presenter.Update(View(now, null) with { HashReadingEnabled = false }, Lookup, settings, now);
        Check(
            disabled.Body == "Map hash unavailable" && disabled.Activity == "Hash lookup off",
            "disabling hash reads clears retained presentation immediately"
        );
        presenter.Update(View(now, bound), Lookup, settings, now);
        var tooOld = presenter.Update(View(now.AddSeconds(16), missing), Lookup, settings, now.AddSeconds(16));
        Check(tooOld.Body == "Map hash unavailable", "a still-selected lobby cannot renew an expired native proof");
        var newCandidate = candidate with { Sha1 = new string('c', 40) };
        var changed = bound with
        {
            Sha1 = newCandidate.Sha1,
            NativeBinding = new(7, "session", 1, "fixture", 0x10000, 0x20000, newCandidate, now),
        };
        presenter.Update(View(now, bound), Lookup, settings, now);
        var changedResult = presenter.Update(View(now, changed), h => new(h, []), settings, now);
        Check(
            changedResult.Body == "Unknown map" && changedResult.Details.Contains(newCandidate.Sha1),
            "a fresh different digest replaces the old verdict immediately"
        );
        presenter.Update(View(now, bound), Lookup, settings, now);
        var mixed = presenter.Update(
            View(now, missing with { Listing = row with { Generation = 999 } }),
            Lookup,
            settings,
            now
        );
        Check(
            mixed.Body == "Map hash unavailable" && !mixed.Details.Contains(sha1),
            "mixed association snapshots cannot preserve a cached result"
        );
        Console.WriteLine($"{checks} badge presentation checks passed.");
    }

    static void CheckVisibility(Action<bool, string> check)
    {
        var policy = new BadgeVisibility();
        var options = new PresentationSettings { HudShortcut = false };
        check(
            new PresentationSettings().HudShortcut && !options.DeepClone().HudShortcut,
            "HUD shortcut defaults on and preserves the chosen setting"
        );
        var local = PresentationPolicy.ForUnknown("No verdict", "", options);
        var unclassified = CompactMapStatus.From(local, flags: MapFlags.OfficialNameDifferentHash);
        var cheat = CompactMapStatus.From(
            local with
            {
                Category = MapDisplayCategory.KnownCheat,
                ReputationKind = MapReputationKind.KnownCheat,
                Label = "Known cheat",
            },
            flags: MapFlags.OfficialNameDifferentHash
        );
        check(
            unclassified.Caption == "Fake map"
                && unclassified.ColorRgb == CompactMapStatus.FakeMapRgb
                && cheat.Caption == "Known cheat",
            "an official-name mismatch distinguishes an unknown map while preserving a cheat verdict"
        );
        var claim = new OfficialNameCheck(
            OfficialNameResult.UnrecognizedFile,
            "Fixture map",
            Conclusion: "Unrecognized hash."
        );
        var preferences = new PresentationSettings();
        preferences.KnownCheat.SoundEnabled = true;
        preferences.KnownCheat.TrayEnabled = false;
        var flagged = PresentationPolicy.ForClaim(local with { Sha256 = new string('f', 64) }, claim, preferences);
        check(
            flagged
                is {
                    Category: MapDisplayCategory.ReviewRequired,
                    ReputationKind: MapReputationKind.FraudulentClaim,
                    Label: "Fake map",
                    SoundEnabled: true,
                    TrayEnabled: false
                }
                && CompactMapStatus.From(flagged)
                    is { Caption: "Fake map", ColorRgb: CompactMapStatus.FakeMapRgb, Strong: true }
                && CompactMapStatus.From(flagged with { IsAdvertised = true, Sha256 = null })
                    is { Caption: "Fake map", Strong: false }
                && PresentationPolicy
                    .ForClaim(local with { Category = MapDisplayCategory.KnownCheat }, claim, preferences)
                    .Category == MapDisplayCategory.KnownCheat
                && PresentationPolicy.ForClaim(local with { Ambiguous = true }, claim, preferences).Category
                    == MapDisplayCategory.Unknown,
            "fake maps share cheat alert preferences while preserving identity evidence, ambiguity and confirmed findings"
        );
        var menu = new MenuSnapshot(MenuPhase.Browser);
        var verdict = MapDisplayCategory.Unknown;
        var flags = MapFlags.None;
        BadgeTarget At(double seconds, bool highlight = false, bool foreground = true, bool hudOpen = false) =>
            policy.Update(
                menu,
                highlight ? "A" : null,
                verdict,
                "",
                flags,
                BadgeMode.Brief,
                foreground,
                hudOpen,
                options.DurationSeconds,
                DateTimeOffset.UnixEpoch.AddSeconds(seconds),
                hudShowsCard: true
            );
        check(
            At(0) == BadgeTarget.Hidden && At(0, highlight: true) == BadgeTarget.Shown,
            "browsing needs a highlighted listing"
        );
        check(
            At(1, highlight: true, foreground: false) == BadgeTarget.Hidden
                && At(1, highlight: true, hudOpen: true) == BadgeTarget.Hidden,
            "another foreground window or an inline HUD card hides the selected listing badge"
        );
        BadgeTarget Listing(string? key, BadgeMode mode, int seconds, bool open = false) =>
            policy.Update(
                menu,
                key,
                verdict,
                "",
                flags,
                mode,
                true,
                open,
                8,
                DateTimeOffset.UnixEpoch.AddSeconds(seconds),
                hudShowsCard: true
            );
        check(
            Listing("A", BadgeMode.Brief, 8) == BadgeTarget.FadeOut
                && Listing("B", BadgeMode.Brief, 9) == BadgeTarget.Shown
                && Listing("B", BadgeMode.Brief, 17) == BadgeTarget.FadeOut,
            "only a different highlight restarts the timer"
        );
        check(
            Listing("B", BadgeMode.WhileBrowsing, 90) == BadgeTarget.Shown
                && Listing("B", BadgeMode.WhileBrowsing, 91, true) == BadgeTarget.Hidden
                && Listing("C", BadgeMode.Never, 92) == BadgeTarget.Hidden,
            "persistent and hidden badge modes while browsing"
        );
        menu = new(MenuPhase.Lobby) { LobbyStay = 10, LobbyPending = true };
        check(
            At(2) == BadgeTarget.Shown && At(9.99) == BadgeTarget.Shown && At(10) == BadgeTarget.FadeOut,
            "a new stay shows immediately and fades at eight seconds"
        );
        menu = menu with { MapFile = "Maps/Fixture~1.w3x", FilledSlots = 3, LobbySha1 = new string('a', 40) };
        check(At(11) == BadgeTarget.FadeOut, "late map path, roster count and digest do not restart a stay");
        menu = menu with { LobbyPending = false };
        check(
            At(12) == BadgeTarget.Shown && At(20) == BadgeTarget.FadeOut,
            "settling reopens the card once even for the same verdict"
        );
        verdict = MapDisplayCategory.KnownCheat;
        check(
            At(21) == BadgeTarget.Shown && At(29) == BadgeTarget.FadeOut,
            "a changed verdict gets its own full interval"
        );
        flags = MapFlags.NotTheAdvertisedFile;
        check(
            At(30, hudOpen: true) == BadgeTarget.Hidden && At(31) == BadgeTarget.Shown && At(38) == BadgeTarget.FadeOut,
            "a warning changes the deadline even under the HUD, and closing the HUD does not extend it"
        );
        options.DurationSeconds = 3;
        menu = menu with { LobbyStay = 11 };
        check(
            At(40) == BadgeTarget.Shown && At(43) == BadgeTarget.FadeOut,
            "a new stay with identical evidence uses the configured duration"
        );
        menu = menu with { LobbyStay = 12 };
        check(At(44) == BadgeTarget.Shown, "another stay can interrupt a fade");
        check(
            Listing(null, BadgeMode.WhileBrowsing, 100) == BadgeTarget.Shown
                && Listing(null, BadgeMode.Never, 100) == BadgeTarget.Hidden,
            "persistent and hidden modes cover the whole stay"
        );
        foreach (
            var phase in new[]
            {
                MenuPhase.Loading,
                MenuPhase.Playing,
                MenuPhase.Results,
                MenuPhase.Menus,
                MenuPhase.Unknown,
            }
        )
        {
            menu = menu with { Phase = phase };
            check(
                At(45, highlight: true) == BadgeTarget.Hidden,
                $"{phase} hides immediately even within the join interval"
            );
        }
        foreach (var mode in Enum.GetValues<BadgeMode>())
        foreach (bool card in new[] { false, true })
        {
            var timeline = new BadgeVisibility();
            BadgeTarget Target(MenuPhase phase, int second, bool open, bool foreground = true) =>
                timeline.Update(
                    new MenuSnapshot(phase),
                    "Fixture listing",
                    verdict,
                    "",
                    flags,
                    mode,
                    foreground,
                    open,
                    8,
                    DateTimeOffset.UnixEpoch.AddSeconds(second),
                    hudShowsCard: card
                );
            var openTarget = card ? BadgeTarget.Hidden : BadgeTarget.Shown;
            var closedTarget = mode switch
            {
                BadgeMode.Brief => BadgeTarget.FadeOut,
                BadgeMode.WhileBrowsing => BadgeTarget.Shown,
                _ => BadgeTarget.Hidden,
            };
            _ = Target(MenuPhase.Browser, 0, false);
            check(
                Target(MenuPhase.Browser, 1, true) == openTarget
                    && Target(MenuPhase.Browser, 60, true, false) == openTarget
                    && Target(MenuPhase.Browser, 61, false) == closedTarget,
                $"{mode}, card {card}: HUD focus and time preserve the open target and the original deadline"
            );
            check(
                Target(MenuPhase.Playing, 62, true, false) == openTarget
                    && Target(MenuPhase.Playing, 63, false) == BadgeTarget.Hidden,
                $"{mode}, card {card}: the HUD controls the badge during gameplay"
            );
        }
    }
}
