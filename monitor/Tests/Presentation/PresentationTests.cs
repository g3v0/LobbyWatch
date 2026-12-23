using System.Text.Json;
using LobbyWatch;

internal static class PresentationTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool condition, string detail)
        {
            if (!condition)
                throw new Exception(detail);
            checks++;
            Console.WriteLine("PASS " + detail);
        }
        string hash = new('a', 64),
            otherHash = new('b', 64),
            sha1 = new('c', 40);
        var settings = new PresentationSettings();
        var runs = Wc3.SimpleApi.WarcraftText.Colors("|c00FF0000Red|r and |Cff22cc11green|R", "Red and green");
        Check(
            runs is [{ Text: "Red", Rgb: 0xff0000 }, { Text: " and ", Rgb: null }, { Text: "green", Rgb: 0x22cc11 }],
            "map text colors use RGB, ignore alpha and reset to the normal ink"
        );
        Check(
            Wc3.SimpleApi.WarcraftText.Colors("|cffee9933Map\u202e|r", "Map").Length == 0
                && Wc3.SimpleApi.WarcraftText.Colors(
                    string.Concat(Enumerable.Repeat("|cffffffff", 60)) + "Map",
                    "Map"
                ).Length == 0,
            "map markup cannot restore hidden direction controls or generate unlimited drawing runs"
        );
        var temp = Directory.CreateTempSubdirectory("ward-player-style-");
        try
        {
            string path = Path.Combine(temp.FullName, "settings.json");
            var store = new SettingsStore(path);
            File.WriteAllText(path, "{\"presentation\":{}}");
            var old = store.Load();
            Check(
                old.Error == null && old.Value.Presentation.BattleTagStyle == BattleTagStyle.TagItalic,
                "An older settings file uses an italic discriminator"
            );
            Check(
                old.Value.Presentation.PlayedTime == PlayedTimeDisplay.StartAndEnd
                    && new PresentationSettings { PlayedTime = (PlayedTimeDisplay)99 }
                        .Normalize()
                        .PlayedTime == PlayedTimeDisplay.StartAndEnd,
                "Older profiles and invalid numeric Played time choices use the start and end display"
            );
            foreach (var choice in Enum.GetValues<PlayedTimeDisplay>())
            {
                var edited = old.Value.DeepClone();
                edited.Presentation.PlayedTime = choice;
                store.Save(edited);
                var saved = store.Load();
                Check(
                    saved.Error == null
                        && saved.Value.Presentation.PlayedTime == choice
                        && old.Value.Presentation.PlayedTime == PlayedTimeDisplay.StartAndEnd,
                    "Played time choice survives cloning and disk reload independently of the original settings: "
                        + choice
                );
            }
            foreach (var style in Enum.GetValues<BattleTagStyle>())
            {
                old.Value.Presentation.BattleTagStyle = style;
                store.Save(old.Value.DeepClone());
                var loaded = store.Load();
                Check(
                    loaded.Error == null
                        && loaded.Value.Presentation.BattleTagStyle == style
                        && File.ReadAllText(path).Contains($"\"{style}\""),
                    "Player name style is saved by name and survives cloning and reload: " + style
                );
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
        Wc3.SimpleApi.BattleTag.TryParse("FixtureOwner#3170", out var ownerTag);
        Wc3.SimpleApi.BattleTag.TryParse("FixtureOwner#3171", out var otherTag);
        var flaggedOwner = new Wc3.SimpleApi.LobbyPlayer(0, 1, 0, "Fixture", ownerTag, true, false, "", "");
        var fromRoster = PlayerOwner.Resolve([flaggedOwner], otherTag!.Display);
        var fromSettings = PlayerOwner.Resolve([], "fixtureowner#3170");
        Check(
            fromRoster.IsOwner(ownerTag) && fromRoster.IsOwner(null, isSelf: true) && !fromRoster.IsOwner(otherTag),
            "The roster flag identifies the owner and takes precedence over preferences"
        );
        Check(
            fromSettings.IsOwner(ownerTag)
                && !fromSettings.IsOwner(otherTag)
                && !fromSettings.ExactSearch("FixtureOwner"),
            "The configured BattleTag matches a full identity key only"
        );
        Check(
            !PlayerOwner.Resolve([], "").IsOwner(null) && !PlayerOwner.Resolve([], null).IsOwner(otherTag),
            "Missing identities do not mark a player as the owner"
        );
        KnownMapReputation Known(MapReputationKind kind, string? verdict = null) =>
            new(
                hash,
                kind,
                kind.ToString(),
                "Immutable fixture evidence for " + kind,
                verdict,
                "fixture-coverage",
                new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                null,
                []
            );

        var cheat = PresentationPolicy.ForLocal(Known(MapReputationKind.KnownCheat), hash, settings);
        Check(
            cheat.Category == MapDisplayCategory.KnownCheat && cheat.Label == "Known cheat" && cheat.Sha256 == hash,
            "exact local known-cheat evidence receives the known-cheat category"
        );
        Check(
            PresentationPolicy.ForLocal(Known(MapReputationKind.ReviewRequired), hash, settings).Category
                == MapDisplayCategory.ReviewRequired,
            "review findings remain separate from confirmed cheat evidence"
        );
        foreach (
            var kind in new[]
            {
                MapReputationKind.TrustedRelease,
                MapReputationKind.PersonalTrust,
                MapReputationKind.OfficialRelease,
            }
        )
        {
            var shown = PresentationPolicy.ForLocal(Known(kind), hash, settings);
            Check(
                shown.Category == MapDisplayCategory.Trusted
                    && shown.ReputationKind == kind
                    && shown.EvidenceLabel == kind.ToString()
                    && shown.Scope.Contains("can still miss a cheat"),
                "source and personal-trust categories retain their distinct evidence: " + kind
            );
        }
        foreach (
            var kind in new[]
            {
                MapReputationKind.KnownLocalFile,
                MapReputationKind.NoKnownSignatureMatch,
                MapReputationKind.ScanIncomplete,
            }
        )
        {
            var shown = PresentationPolicy.ForLocal(Known(kind), hash, settings);
            Check(
                shown.Category == MapDisplayCategory.Unknown
                    && shown.ReputationKind == kind
                    && shown.EvidenceLabel == kind.ToString()
                    && shown.EvidenceDetail.Contains(kind.ToString()),
                "unknown presentation preserves the exact evidence distinction: " + kind
            );
        }
        Check(
            PresentationPolicy.ForLocal(Known((MapReputationKind)999), hash, settings).Category
                == MapDisplayCategory.Unknown,
            "unrecognized reputation kind cannot become trusted or clean"
        );
        var noMatch = PresentationPolicy.ForLocal(
            Known(MapReputationKind.NoKnownSignatureMatch, "no_known_signature_match"),
            hash,
            settings
        );
        Check(
            noMatch.Label == "Unknown / unverified"
                && noMatch.EvidenceDetail.Contains("no_known_signature_match")
                && noMatch.EvidenceDetail.Contains("fixture-coverage"),
            "no-signature result keeps scan verdict and coverage without a clean label"
        );
        Check(
            !new[] { settings.KnownCheat, settings.ReviewRequired, settings.Trusted, settings.Unknown }.Any(s =>
                s.Label.Contains("clean", StringComparison.OrdinalIgnoreCase)
            ),
            "default category labels never claim a map is clean"
        );

        var conflicted = Known(MapReputationKind.KnownCheat, "no_known_signature_match") with
        {
            CatalogEntries =
            [
                new(hash, "Fixture", "1", "local", "trusted_release"),
                new(hash, "Fixture", "1", "local", "known_cheat"),
            ],
            OfficialSource = new("Official release match", "Same publisher bytes", "https://example.test/release"),
        };
        var conflict = PresentationPolicy.ForLocal(conflicted, hash, settings);
        Check(
            conflict.Category == MapDisplayCategory.KnownCheat
                && conflict.EvidenceDetail.Contains("no_known_signature_match")
                && conflict.EvidenceDetail.Contains("Official release match"),
            "resolved catalog-cheat priority survives contradictory trust and scan context without discarding that context"
        );
        Check(
            PresentationPolicy.ForLocal(Known(MapReputationKind.TrustedRelease), (string?)null, settings).Category
                == MapDisplayCategory.Unknown
                && PresentationPolicy.ForLocal(Known(MapReputationKind.TrustedRelease), "", settings).Sha256 is null,
            "missing accepted local hash always yields unverified presentation"
        );
        Check(
            PresentationPolicy.ForLocal(Known(MapReputationKind.TrustedRelease), otherHash, settings).Category
                == MapDisplayCategory.Unknown,
            "classification for different bytes cannot apply to the selected local file"
        );
        var localFingerprint = new FileFingerprint("fixture.w3x", hash, 12, 34, "file:identity");
        Check(
            PresentationPolicy.ForLocal(Known(MapReputationKind.KnownCheat), localFingerprint, settings).Category
                == MapDisplayCategory.KnownCheat
                && PresentationPolicy
                    .ForLocal(Known(MapReputationKind.KnownCheat), localFingerprint with { Identity = "" }, settings)
                    .Category == MapDisplayCategory.Unknown,
            "fingerprint overload requires an observed file identity"
        );
        Check(
            PresentationPolicy.ForLocal(null, hash.ToUpperInvariant(), settings).Category == MapDisplayCategory.Unknown
                && PresentationPolicy.ForLocal(null, hash.ToUpperInvariant(), settings).Sha256 == hash,
            "valid manually verified SHA-256 survives absent reputation and normalizes case"
        );
        var mismatch = PresentationPolicy.ForReview(
            "Official filename · hash mismatch",
            "Name matches but verified bytes differ",
            settings,
            hash
        );
        Check(
            mismatch.Category == MapDisplayCategory.ReviewRequired
                && mismatch.EvidenceLabel.Contains("mismatch")
                && mismatch.ReputationKind is null,
            "filename mismatch can request review without claiming a cheatpack match"
        );
        Check(
            PresentationPolicy.ForUnknown("Read failed", "The file is still downloading", settings).Sha256 is null,
            "read errors can retain an explicit unknown reason without a selected digest"
        );

        var priorTrusted = PresentationPolicy.ForAdvertised(
            new(sha1, [Known(MapReputationKind.TrustedRelease)]),
            settings
        );
        Check(
            priorTrusted.Category == MapDisplayCategory.Trusted
                && priorTrusted.IsAdvertised
                && priorTrusted.EvidenceLabel.Contains("no local file checked")
                && priorTrusted.Sha256 is null
                && priorTrusted.AdvertisedSha1 == sha1,
            "a trusted map known by its advertised hash is trusted, and is not presented as checked bytes"
        );
        var heldTrusted = PresentationPolicy.ForAdvertised(
            new(sha1, [Known(MapReputationKind.TrustedRelease)])
            {
                Held = new("C:/Maps/renamed.w3x", hash, 1, 1, "id", sha1),
            },
            settings
        );
        Check(
            heldTrusted.Category == MapDisplayCategory.Trusted
                && !heldTrusted.IsAdvertised
                && heldTrusted.Sha256 == hash
                && heldTrusted.AdvertisedSha1 == sha1,
            "a file on this computer with the advertised hash makes the verdict one for checked bytes"
        );
        var priorCheat = PresentationPolicy.ForAdvertised(new(sha1, [Known(MapReputationKind.KnownCheat)]), settings);
        Check(
            priorCheat.Category == MapDisplayCategory.KnownCheat
                && priorCheat.IsAdvertised
                && priorCheat.Label.StartsWith("Advertised · ")
                && priorCheat.Scope.Contains("does not verify the listing or the downloaded file")
                && priorCheat.Sha256 is null,
            "advertised negative evidence can warn while retaining its unverified scope"
        );
        var ambiguous = PresentationPolicy.ForAdvertised(
            new(
                sha1,
                [
                    Known(MapReputationKind.KnownCheat),
                    Known(MapReputationKind.TrustedRelease) with
                    {
                        Sha256 = otherHash,
                    },
                ]
            ),
            settings
        );
        Check(
            ambiguous.Category == MapDisplayCategory.ReviewRequired
                && ambiguous.Sha256 is null
                && ambiguous.ReputationKind is null
                && ambiguous.EvidenceDetail.Contains(hash)
                && ambiguous.EvidenceDetail.Contains(otherHash)
                && ambiguous.EvidenceDetail.Contains("none was selected"),
            "ambiguous advertised identities retain negative evidence and select no local file"
        );
        Check(
            PresentationPolicy.ForAdvertised(new(sha1, []), settings).Category == MapDisplayCategory.Unknown
                && PresentationPolicy.ForAdvertised(null, settings).Category == MapDisplayCategory.Unknown,
            "absent advertised candidates remain unknown"
        );
        Check(
            PresentationPolicy
                .ForAdvertised(new(sha1, [Known(MapReputationKind.KnownCheat) with { Sha256 = "invalid" }]), settings)
                .Category == MapDisplayCategory.Unknown,
            "invalid prior SHA-256 evidence cannot be presented as a cheat match"
        );

        settings.KnownCheat.Label = "Hacked";
        settings.KnownCheat.ColorRgb = "#ab12ef";
        settings.KnownCheat.SoundEnabled = true;
        var customized = PresentationPolicy.ForLocal(Known(MapReputationKind.KnownCheat), hash, settings);
        Check(
            customized.Label == "Hacked"
                && customized.ColorRgb == "#AB12EF"
                && customized.SoundEnabled
                && customized.EvidenceLabel == "KnownCheat"
                && customized.EvidenceDetail.Contains("Immutable fixture evidence"),
            "editable presentation changes do not rewrite evidence"
        );
        settings.KnownCheat.Label = "Changed later";
        settings.KnownCheat.ColorRgb = "#000000";
        Check(
            customized.Label == "Hacked" && customized.ColorRgb == "#AB12EF",
            "accepted presentation is an immutable snapshot of settings"
        );
        settings.Unknown.Label = "Custom label";
        var customizedUnknown = PresentationPolicy.ForLocal(Known(MapReputationKind.ScanIncomplete), hash, settings);
        Check(
            customizedUnknown.Label == "Custom label" && customizedUnknown.EvidenceLabel == "ScanIncomplete",
            "custom labels cannot erase incomplete-scan evidence"
        );

        var defaults = new Settings().Normalize();
        Check(
            !defaults.Observation.RequireMenuConfirmation
                && !LobbyWatch.Json.Read<Settings>("{\"observation\":{}}").Observation.RequireMenuConfirmation,
            "new and older settings default to automatic initial session discovery"
        );
        var confirmationCopy = defaults.DeepClone();
        confirmationCopy.Observation.RequireMenuConfirmation = true;
        Check(
            !defaults.Observation.RequireMenuConfirmation && confirmationCopy.Observation.RequireMenuConfirmation,
            "menu confirmation preference is independently cloned and never changes the live draft"
        );
        Check(
            LobbyWatch
                .Json.Read<Settings>("{\"observation\":{\"require_menu_confirmation\":true}}")
                .Observation.RequireMenuConfirmation,
            "an explicitly saved strict preference remains enabled"
        );
        Check(
            defaults.Observation.MenuTransport == MenuTransportKind.DirectSocket
                && defaults.Observation.ListingIdentityEnabled
                && defaults.Observation.OpenMapDetectionEnabled
                && defaults.MenuDetectionEnabled,
            "observation defaults preserve the existing direct transport and feature permissions"
        );
        Check(
            defaults.Presentation.BadgeMode == BadgeMode.Never && !defaults.Presentation.KnownCheat.SoundEnabled,
            "the desktop badge and sound remain opt-in"
        );
        var invalid = new Settings
        {
            MapsFolder = null!,
            GameExecutable = null!,
            Observation = null!,
            Presentation = new()
            {
                KnownCheat = null!,
                Unknown = new() { Label = "\nspoof", ColorRgb = "red" },
                ReviewRequired = new() { Label = new string('x', 49), ColorRgb = "#GG0000" },
                Trusted = new() { Label = " ", ColorRgb = null! },
                MonitorIndex = -10,
                Corner = (DisplayCorner)999,
                Opacity = double.NaN,
                DurationSeconds = int.MaxValue,
            },
        }.Normalize();
        Check(
            invalid.Observation is not null
                && invalid.MapsFolder.Length > 0
                && invalid.GameExecutable == ""
                && invalid.Presentation.KnownCheat.Label == "Known cheat",
            "null deserialized settings sections and strings receive safe defaults"
        );
        Check(
            invalid.Presentation.Unknown.Label == "Unknown / unverified"
                && invalid.Presentation.Unknown.ColorRgb == "#5D6675"
                && invalid.Presentation.ReviewRequired.Label == "Review required"
                && invalid.Presentation.Trusted.Label == "Trusted source",
            "control characters, oversized labels and invalid colors receive category defaults"
        );
        Check(
            new CategoryPresentationSettings { Label = "Hidden\u202Elabel" }
                .Normalize(MapDisplayCategory.Unknown)
                .Label == "Unknown / unverified"
                && new CategoryPresentationSettings { Label = "Hidden\u200Blabel" }
                    .Normalize(MapDisplayCategory.Unknown)
                    .Label == "Unknown / unverified",
            "Unicode format and bidirectional controls cannot spoof editable category labels"
        );
        Check(
            new CategoryPresentationSettings { Label = "label\t" }
                .Normalize(MapDisplayCategory.Unknown)
                .Label == "Unknown / unverified"
                && new CategoryPresentationSettings { Label = "\u2028label" }
                    .Normalize(MapDisplayCategory.Unknown)
                    .Label == "Unknown / unverified"
                && new CategoryPresentationSettings { Label = "  Custom label  " }
                    .Normalize(MapDisplayCategory.Unknown)
                    .Label == "Custom label",
            "edge controls are rejected before trimming while ordinary surrounding spaces remain supported"
        );
        Check(
            invalid.Presentation.MonitorIndex == 0
                && invalid.Presentation.Corner == DisplayCorner.TopRight
                && invalid.Presentation.Opacity == 0.9
                && invalid.Presentation.DurationSeconds == 60,
            "display monitor, corner, opacity and duration are bounded on normalization"
        );
        var clamps = new PresentationSettings
        {
            MonitorIndex = 99,
            Opacity = -1,
            DurationSeconds = -1,
        }.Normalize();
        Check(
            clamps.MonitorIndex == 0 && clamps.Opacity == 0.35 && clamps.DurationSeconds == 2,
            "low opacity and duration values cannot make an unusable display"
        );
        Check(
            new ObservationSettings { MenuTransport = (MenuTransportKind)999 }
                .Normalize()
                .MenuTransport == MenuTransportKind.Disabled,
            "undefined numeric transport settings disable observation instead of enabling memory reads"
        );
        var badTransport = LobbyWatch
            .Json.Read<Settings>(
                "{\"monitoring_enabled\":false,\"observation\":{\"menu_transport\":\"not-a-provider\"}}"
            )
            .Normalize();
        Check(
            !badTransport.MonitoringEnabled && badTransport.Observation.MenuTransport == MenuTransportKind.Disabled,
            "unknown transport names disable observation without discarding other saved settings"
        );
        Check(
            LobbyWatch
                .Json.Read<Settings>("{\"observation\":{\"menu_transport\":[1,2]}}")
                .Normalize()
                .Observation.MenuTransport == MenuTransportKind.Disabled
                && LobbyWatch
                    .Json.Read<Settings>("{\"observation\":{\"menu_transport\":null}}")
                    .Normalize()
                    .Observation.MenuTransport == MenuTransportKind.Disabled,
            "malformed and null transport values cannot fall back to an enabled memory reader"
        );
        Check(
            LobbyWatch
                .Json.Read<Settings>("{\"observation\":{\"menu_transport\":\"directsocket\"}}")
                .Normalize()
                .Observation.MenuTransport == MenuTransportKind.DirectSocket,
            "valid case-insensitive transport names remain accepted"
        );
        var clone = defaults.DeepClone();
        clone.Presentation.KnownCheat.Label = "Edited";
        clone.Observation.OpenMapDetectionEnabled = false;
        Check(
            defaults.Presentation.KnownCheat.Label == "Known cheat" && defaults.Observation.OpenMapDetectionEnabled,
            "settings dialog clone edits cannot mutate live nested settings before acceptance"
        );
        clone.Presentation.Corner = DisplayCorner.BottomLeft;
        clone.Observation.MenuTransport = MenuTransportKind.Disabled;
        string serialized = LobbyWatch.Json.Write(clone);
        var roundtrip = LobbyWatch.Json.Read<Settings>(serialized).Normalize();
        Check(
            roundtrip.Presentation.KnownCheat.Label == "Edited"
                && roundtrip.Presentation.Corner == DisplayCorner.BottomLeft
                && roundtrip.Observation.MenuTransport == MenuTransportKind.Disabled
                && serialized.Contains("\"BottomLeft\"")
                && serialized.Contains("\"Disabled\""),
            "new typed settings enums and nested styles roundtrip through readable JSON"
        );
        Check(
            LobbyWatch.Json.Write(MapReputationKind.KnownCheat) == "1",
            "new enum converters do not alter existing reputation serialization"
        );
        var oldSettings = LobbyWatch
            .Json.Read<Settings>("{\"monitoring_enabled\":false,\"menu_detection_enabled\":false}")
            .Normalize();
        Check(
            !oldSettings.MonitoringEnabled
                && !oldSettings.MenuDetectionEnabled
                && oldSettings.Observation.OpenMapDetectionEnabled,
            "old settings preserve monitoring choices and receive compatible new defaults"
        );
        var nullSettings = LobbyWatch.Json.Read<Settings>("{\"observation\":null,\"presentation\":null}").Normalize();
        Check(
            nullSettings.Observation.MenuTransport == MenuTransportKind.DirectSocket
                && nullSettings.Presentation.Unknown.Label == "Unknown / unverified",
            "explicit null nested JSON sections normalize safely"
        );

        var gate = new PresentationAlertGate(2);
        Check(
            gate.TryAccept("file-a", cheat) && !gate.TryAccept("FILE-A", cheat),
            "repeated observations and case aliases emit one eligible alert"
        );
        Check(
            !gate.TryAccept("file-a", cheat with { Label = "Renamed", ColorRgb = "#FFFFFF" }),
            "cosmetic preference edits do not trigger duplicate evidence alerts"
        );
        Check(gate.TryAccept("file-a", noMatch), "an evidence category change can issue a new alert");
        Check(
            gate.TryAccept("file-b", cheat) && gate.Count == 2 && gate.TryAccept("file-a", cheat),
            "alert history stays bounded and evicted identities can alert again"
        );
        gate.Clear();
        Check(
            gate.Count == 0 && gate.TryAccept("file-a", cheat) && gate.TryAccept("file-a", priorCheat),
            "explicit scope reset clears alert history and advertised evidence has a separate key"
        );
        Check(
            !gate.TryAccept("", cheat) && !gate.TryAccept(new string('x', 513), cheat),
            "empty or oversized observation keys do not enter alert history"
        );
        Console.WriteLine($"{checks} presentation checks passed.");
    }
}
