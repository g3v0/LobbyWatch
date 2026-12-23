using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static FileFingerprint FixtureFingerprint(string path, string sha1, string sha256)
    {
        var stamp = Fingerprints.ReadStamp(path);
        return new(path, sha256, stamp.Length, stamp.LastWriteTicks, stamp.Identity, sha1, stamp.ChangeTicks);
    }

    static void WriteTitleMatchFixture(string state)
    {
        var fixture = WriteIdentityFixture(state, downloaded: false);
        string alias = Path.Combine(fixture.Maps, "Tournament backup.w3x");
        WriteLocalMap(alias, "|cff77ccaaRiver Crossing|r");
        WriteLocalMap(fixture.SavedPath, "River Crossing");
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        LocalMapInventory.Read(catalog, alias, fixture.Maps);
        LocalMapInventory.Read(catalog, fixture.SavedPath, fixture.Maps);
        catalog.SaveLobby(
            new(
                "fixture-title-match",
                "River Crossing practice",
                "",
                "River Crossing",
                IdentityFixture.Listed,
                new string('c', 40),
                "Played",
                DateTimeOffset.UtcNow
            )
        );
    }

    /// <summary>
    /// The publisher's release is on disk. A host advertises the same file name
    /// with another hash, so Warcraft saves a second copy as "~1". Checks and captures share it, so the
    /// images show the state the checks assert.
    /// </summary>
    internal sealed record IdentityFixture(string Maps)
    {
        public const string File = "Legion_TD_11.5-beta2_Team_OZE.w3x",
            Listed = "Maps/Download/" + File;
        public const string Lobby = "ltd 3v3 no leavers",
            Host = "SampleMoss#3132",
            MapName = "Legion TD 11.5-beta2 Team OZE";
        public static readonly string OfficialSha1 = new('1', 40),
            OfficialSha256 = new('1', 64),
            OtherSha1 = new('2', 40),
            OtherSha256 = new('2', 64);
        public string OfficialPath => Path.Combine(Maps, File);
        public string SavedPath => Path.Combine(Maps, "Legion_TD_11.5-beta2_Team_OZE~1.w3x");
        public FileFingerprint Saved => FixtureFingerprint(SavedPath, OtherSha1, OtherSha256);

        GameListing Row(DateTimeOffset now) => new(7, Lobby, MapName, Listed, Host, 1, 8, 10, now, now, "sample", 1);

        /// <summary>The listing highlighted in Custom Games, its hash read from the game's own table.</summary>
        public MenuActivityView Highlighted(
            string sha1,
            string? lobbyName = null,
            long generation = 1,
            string host = Host
        )
        {
            var now = DateTimeOffset.UtcNow;
            var row = Row(now) with { Name = lobbyName ?? Lobby, Generation = generation, Host = host };
            if (sha1.Length == 0)
                return new(
                    new(MenuPhase.Browser),
                    new(new(row, now), null, "Waiting for the advertised hash", true),
                    true,
                    1,
                    1
                );
            // Synthetic fixture proof only; the library keeps this constructor
            // internal so ordinary callers cannot manufacture native evidence.
            var proof = (NativeListingProof)
                typeof(NativeListingProof)
                    .GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Single(c => c.GetParameters().Length == 8)
                    .Invoke([
                        7,
                        "sample",
                        generation,
                        "sample",
                        0x1000UL,
                        0x2000UL,
                        new MapCandidate(row.MapFile, row.Host, sha1, ""),
                        now,
                    ]);
            var association = new ListingAssociation(
                row,
                AssociationStatus.ListingIdBound,
                sha1,
                "Hash confirmed for this listing.",
                now
            )
            {
                NativeBinding = proof,
            };
            return new(new(MenuPhase.Browser), new(new(row, now), association, "Sample listing", true), true, 1, 1);
        }

        /// <summary>The same lobby after joining: settled under the name Warcraft saved the map as.</summary>
        public MenuActivityView Joined(string sha1, MenuPhase phase = MenuPhase.Lobby) =>
            Highlighted(sha1) with
            {
                Menu = new MenuSnapshot(phase, MapName: MapName, MapFile: SavedPath.Replace('\\', '/'))
                {
                    LobbyName = Lobby,
                    Host = Host,
                    LobbySha1 = sha1,
                    LobbyStay = 9,
                    JoinedListing = Row(DateTimeOffset.UtcNow),
                },
            };
    }

    /// <summary>
    /// Writes the fixture into a state folder that no window has opened yet:
    /// the two map files, their hashes, the publisher's list and the maps folder setting.
    /// </summary>
    /// <param name="downloaded">False for the moment before joining: only the publisher's file is indexed.</param>
    static IdentityFixture WriteIdentityFixture(string state, bool cheat = false, bool downloaded = true)
    {
        var fixture = new IdentityFixture(Path.Combine(state, "Maps", "Download"));
        Directory.CreateDirectory(fixture.Maps);
        File.WriteAllText(fixture.OfficialPath, "Harmless fixture: the publisher's file");
        File.WriteAllText(fixture.SavedPath, "Harmless fixture: another file under the same name");
        using (var catalog = new Catalog(Path.Combine(state, "catalog.sqlite")))
        {
            catalog.RecordFingerprint(
                FixtureFingerprint(fixture.OfficialPath, IdentityFixture.OfficialSha1, IdentityFixture.OfficialSha256)
            );
            if (downloaded)
                catalog.RecordFingerprint(fixture.Saved);
            if (cheat)
                catalog.Import(
                    new(1, [new(IdentityFixture.OtherSha256, "Sample cheat", "1", "fixture", "known_cheat")])
                );
        }
        string page = OfficialSources.LegionPage;
        File.WriteAllText(
            Path.Combine(state, "official-sources.json"),
            Json.Write(
                new OfficialSnapshot(
                    DateTime.UtcNow,
                    [
                        new(
                            IdentityFixture.File,
                            "v11.5-beta2",
                            IdentityFixture.OfficialSha256,
                            page + "/tag/v11.5-beta2",
                            page + "/download/v11.5-beta2/" + IdentityFixture.File,
                            1,
                            DateTime.UtcNow,
                            true
                        ),
                    ]
                )
            )
        );
        var settings = new SettingsStore(Path.Combine(state, "settings.json"));
        var saved = settings.Load().Value;
        saved.MapsFolder = fixture.Maps;
        settings.Save(saved);
        return fixture;
    }

    // Two byte-identical paths for the selected release, plus an earlier official upload under its original name.
    static IdentityFixture WriteOfficialAliasesFixture(string state)
    {
        var fixture = WriteIdentityFixture(state);
        File.Copy(fixture.OfficialPath, fixture.SavedPath, overwrite: true);
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        catalog.RecordFingerprint(
            fixture.Saved with
            {
                Sha1 = IdentityFixture.OfficialSha1,
                Sha256 = IdentityFixture.OfficialSha256,
            }
        );
        var earlier = Directory.CreateDirectory(Path.Combine(fixture.Maps, "Earlier")).FullName;
        var path = Path.Combine(earlier, IdentityFixture.File);
        File.WriteAllText(path, "Earlier official upload fixture");
        catalog.RecordFingerprint(FixtureFingerprint(path, IdentityFixture.OtherSha1, IdentityFixture.OtherSha256));
        using var publisher = new OfficialSources(state);
        var list = publisher.Snapshot;
        list.Releases.Add(
            list.Releases.Single() with
            {
                Sha256 = IdentityFixture.OtherSha256,
                AssetId = 2,
                Superseded = true,
            }
        );
        File.WriteAllText(Path.Combine(state, "official-sources.json"), Json.Write(list));
        catalog.SaveLobby(
            new(
                "official-aliases",
                "Sample game",
                IdentityFixture.Host,
                IdentityFixture.MapName,
                IdentityFixture.Listed,
                IdentityFixture.OfficialSha1,
                "Played",
                DateTimeOffset.UtcNow
            )
        );
        return fixture;
    }

    // An older Played row can carry the local save name even though the lobby
    // digest identifies the publisher's unnumbered file.
    static IdentityFixture WritePlayedOfficialFixture(string state)
    {
        var fixture = WriteIdentityFixture(state, cheat: true);
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        for (int copy = 2; copy <= 4; copy++)
        {
            string path = Path.Combine(
                fixture.Maps,
                Path.GetFileNameWithoutExtension(IdentityFixture.File) + $"~{copy}.w3x"
            );
            string sha1 = new((char)('a' + copy), 40),
                sha256 = new((char)('a' + copy), 64);
            File.WriteAllText(path, $"Fixture variant {copy}");
            catalog.RecordFingerprint(FixtureFingerprint(path, sha1, sha256));
            if (copy == 3)
                catalog.Import(new(1, [new(sha256, "Sample cheat", "1", "fixture", "known_cheat")]));
        }
        catalog.SaveLobby(
            new(
                "fixture-played-official",
                "Sample Lobby",
                IdentityFixture.Host,
                IdentityFixture.MapName,
                fixture.SavedPath,
                IdentityFixture.OfficialSha1,
                "Played",
                DateTimeOffset.UtcNow
            )
        );
        return fixture;
    }

    // The old lobby has already settled when the owner leaves. Only incoming
    // messages decide whether the next highlight reaches the browser card.
    static MenuActivityView HighlightAfterQuickLeave(MainForm form, IdentityFixture fixture)
    {
        var menu = new MenuState();
        menu.Apply(
            System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    messageType = "GameLobbySetup",
                    payload = new
                    {
                        lobbyName = "Previous lobby",
                        mapData = new { mapName = IdentityFixture.MapName, mapPath = fixture.SavedPath },
                    },
                }
            )
        );
        var room = new MenuActivityView(
            menu.Snapshot with
            {
                LobbyPending = false,
                Host = "SampleElm#3127",
                LobbySha1 = IdentityFixture.OtherSha1,
            },
            new(null, null, "", true),
            true,
            1,
            1
        );
        form.DiagnosticMonitoringView(room);
        menu.Apply("""{"messageType":"MultiplayerGameLeave","payload":{}}""");
        form.DiagnosticMonitoringView(room with { Menu = menu.Snapshot });
        menu.Apply(
            System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    messageType = "GameList",
                    payload = new
                    {
                        games = new[]
                        {
                            new
                            {
                                id = 7,
                                name = IdentityFixture.Lobby,
                                mapFile = IdentityFixture.Listed,
                                mapProperties = new
                                {
                                    playerHost = IdentityFixture.Host,
                                    mapName = IdentityFixture.MapName,
                                },
                            },
                        },
                    },
                }
            )
        );
        return fixture.Highlighted(IdentityFixture.OfficialSha1) with { Menu = menu.Snapshot };
    }

    // Deliberately put the unknown copy first by path. The publisher's file
    // and the lobby file each have two locations, inserted in reverse order.
    static IdentityFixture WriteFileGroupsFixture(string state)
    {
        var fixture = WriteIdentityFixture(state, cheat: true);
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        foreach (
            var (folder, sha1, sha256) in new[]
            {
                ("Z-official", IdentityFixture.OfficialSha1, IdentityFixture.OfficialSha256),
                ("Z-lobby", IdentityFixture.OtherSha1, IdentityFixture.OtherSha256),
                ("A-unknown", new string('7', 40), new string('7', 64)),
            }
        )
        {
            string directory = Directory.CreateDirectory(Path.Combine(fixture.Maps, folder)).FullName;
            string path = Path.Combine(directory, folder == "Z-lobby" ? "Renamed copy.w3x" : IdentityFixture.File);
            File.WriteAllText(path, "Harmless file-group fixture");
            catalog.RecordFingerprint(FixtureFingerprint(path, sha1, sha256));
        }
        return fixture;
    }

    static (IdentityFixture Fixture, FileFingerprint Observed, FileFingerprint Copy) WriteObservedLobbyFileFixture(
        string state
    )
    {
        var fixture = WriteIdentityFixture(state, downloaded: false);
        string alias = Path.Combine(fixture.Maps, "Sample map copy.w3x");
        File.Copy(fixture.SavedPath, alias);
        var observed = Task.Run(() => Fingerprints.Hash(fixture.SavedPath, requiredRoot: fixture.Maps))
            .GetAwaiter()
            .GetResult();
        var copy = Task.Run(() => Fingerprints.Hash(alias, requiredRoot: fixture.Maps)).GetAwaiter().GetResult();
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        catalog.RecordFingerprint(observed);
        catalog.RecordFingerprint(copy);
        return (fixture, observed, copy);
    }

    static (IdentityFixture Fixture, FileFingerprint Observed) WriteDownloadedOfficialFixture(string state)
    {
        var (fixture, observed, _) = WriteObservedLobbyFileFixture(state);
        string list = Path.Combine(state, "official-sources.json");
        var publisher = Json.Read<OfficialSnapshot>(File.ReadAllText(list));
        File.WriteAllText(
            list,
            Json.Write(publisher with { Releases = [publisher.Releases.Single() with { Sha256 = observed.Sha256 }] })
        );
        return (fixture, observed);
    }

    static void SettleObservedLobbyFileFixture(MainForm form, MenuActivityView joined, FileFingerprint observed)
    {
        form.DiagnosticMonitoringView(joined);
        form.DiagnosticDiscoveryTick();
        var limit = Environment.TickCount64 + 6000;
        while (form.DiagnosticWork.Hashing && Environment.TickCount64 < limit)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        form.DiagnosticMonitoringView(joined);
        if (form.DiagnosticHash(observed.Path) != observed.Sha256)
            throw new InvalidOperationException("The settled fixture file did not pass its same-stay check.");
    }
}
