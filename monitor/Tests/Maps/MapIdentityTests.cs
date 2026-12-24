using LobbyWatch;
using LobbyWatch.Replays;

/// <summary>
/// Which file a map is: what the host advertised, which local files have that
/// hash or that name, and what the publisher lists under the name. The first
/// listing uses the file name of an official release already on disk and
/// advertises a different hash.
/// </summary>
internal static class MapIdentityTests
{
    const string Name = "Legion_TD_11.5-beta2_Team_OZE.w3x",
        Listed = "Maps/Download/" + Name;

    static string Hex(char digit, int length) => new(digit, length);

    static void CheckReleaseClaims(
        Catalog catalog,
        DateTime now,
        OfficialRelease first,
        OfficialRelease second,
        Action<bool, string> check
    )
    {
        var snapshot = new OfficialSnapshot(now, [first, second]);
        OfficialNameCheck Compare(string title, params string[] hashes) =>
            MapIdentityReport.OfficialName(catalog, snapshot, now, first.Name, "", hashes, "This file", title);

        const string matchingTitle = "Legion TD 11.5-beta2";
        const string otherTitle = "Legion TD 11.5-beta3";
        var agreed = Compare(matchingTitle, first.Sha256, first.Sha256);
        check(
            agreed is { Result: OfficialNameResult.Match, Files.Count: 1 },
            "a filename and title naming the same release produce one publisher file"
        );
        var filenameOnly = Compare(otherTitle, first.Sha256);
        check(
            filenameOnly is { Result: OfficialNameResult.DifferentHash, Files.Count: 2, By: "file name and map name" },
            "matching only the filename cannot satisfy a conflicting map title"
        );
        check(
            Compare(otherTitle, second.Sha256).Result == OfficialNameResult.DifferentHash,
            "matching only the title cannot satisfy a conflicting filename"
        );
        check(
            Compare(matchingTitle, first.Sha256, second.Sha256).Result == OfficialNameResult.CannotCompare,
            "ambiguous file identities take precedence over a matching release"
        );
    }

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

        Check(
            MapFileNames.Released("Maps/Download/a~1.w3x") == "a.w3x"
                && MapFileNames.Released(@"C:\Maps\a~12.w3x") == "a.w3x"
                && MapFileNames.Released("a~b.w3x") == "a~b.w3x"
                && MapFileNames.Released("a~1b.w3x") == "a~1b.w3x"
                && MapFileNames.Leaf("Maps/x/b.w3x") == "b.w3x",
            "only Warcraft's ~N before the extension is removed from a file name"
        );
        Check(
            MapFileNames.SameRelease("A~2.W3X", "maps/a.w3x") && !MapFileNames.SameRelease("", ""),
            "a saved copy has the name it was released under"
        );
        Check(
            LegionReplayMaps.VersionFromFileName(@"C:\Maps\Download\Legion_TD_11.5-beta2_Team_OZE~1.w3x")
                == "11.5-beta2"
                && LegionReplayMaps.VersionFromFileName("Legion_TD_11.5-beta2_Team_OZE.w3x") == "11.5-beta2"
                && LegionReplayMaps.VersionFromFileName("Other.w3x") == null,
            "the Legion version is still read from a saved copy's name"
        );
        Check(
            MapFlagText
                .Labels(
                    MapFlags.SameNameDifferentFile | MapFlags.OfficialNameDifferentHash | MapFlags.NotTheAdvertisedFile
                )
                .SequenceEqual([MapFlagText.NotAdvertised, MapFlagText.OfficialName, MapFlagText.SameName])
                && MapFlagText.Joined(MapFlags.None) == "",
            "warnings are named in one fixed order"
        );

        MapFlags[] expected =
        [
            MapFlags.None,
            MapFlags.OfficialNameDifferentHash,
            MapFlags.SameNameDifferentFile,
            MapFlags.OfficialNameDifferentHash,
            MapFlags.NotTheAdvertisedFile,
            MapFlags.NotTheAdvertisedFile,
            MapFlags.NotTheAdvertisedFile,
            MapFlags.NotTheAdvertisedFile,
        ];
        for (int mask = 0; mask < expected.Length; mask++)
            Check(MapFlagText.Primary((MapFlags)mask) == expected[mask], $"Primary warning for mask {mask}");

        string scratch = Path.Combine(Path.GetTempPath(), "WC3Identity-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(scratch, "Maps", "Download");
        Directory.CreateDirectory(root);
        try
        {
            using var catalog = new Catalog(Path.Combine(scratch, "catalog.sqlite"));
            FileFingerprint Put(string file, string sha1, string sha256)
            {
                string path = Path.Combine(root, file);
                File.WriteAllText(path, "Harmless identity fixture");
                var stamp = Fingerprints.ReadStamp(path);
                var fingerprint = new FileFingerprint(
                    path,
                    sha256,
                    stamp.Length,
                    stamp.LastWriteTicks,
                    stamp.Identity,
                    sha1,
                    stamp.ChangeTicks
                );
                catalog.RecordFingerprint(fingerprint);
                return fingerprint;
            }
            string publisher1 = Hex('1', 40),
                publisher256 = Hex('1', 64),
                other1 = Hex('2', 40),
                other256 = Hex('2', 64);
            DateTime now = DateTime.UtcNow;
            OfficialRelease Release(string name, string sha256, string version = "v11.5-beta2") =>
                new(
                    name,
                    version,
                    sha256,
                    OfficialSources.LegionPage + "/tag/" + version,
                    OfficialSources.LegionPage + "/download/" + version + "/" + name,
                    1,
                    now,
                    false
                );
            var sources = new OfficialSnapshot(now, [Release(Name, publisher256)]);

            CheckReleaseClaims(
                catalog,
                now,
                sources.Releases[0],
                Release("Legion_TD_11.5-beta3_Team_OZE.w3x", other256, "v11.5-beta3"),
                Check
            );
            var later = MapIdentityReport.OfficialName(
                catalog,
                sources,
                now,
                "renamed.w3x",
                "",
                [new string('d', 64)],
                "This file",
                "Legion TD 11.5-beta4"
            );
            Check(
                later.Result == OfficialNameResult.UnpublishedVersion
                    && later.Source == OfficialSources.LegionPage
                    && MapIdentityReport
                        .OfficialName(
                            catalog,
                            sources,
                            now,
                            "renamed.w3x",
                            other1,
                            [],
                            "The advertised file",
                            "Legion TD 11.5-beta4"
                        )
                        .Result == OfficialNameResult.UnpublishedVersion
                    && MapIdentityReport
                        .OfficialName(
                            catalog,
                            sources,
                            now.AddMinutes(31),
                            "renamed.w3x",
                            "",
                            [new string('d', 64)],
                            "This file",
                            "Legion TD 11.5-beta4"
                        )
                        .Result == OfficialNameResult.UnrecognizedFile,
                "an expired latest-version check still leaves a supported series with an unknown file hash"
            );
            foreach (
                var (name, title) in new[]
                {
                    ("Legion_TD_11_2c-hf1_TeamOZE.w3x", "Legion TD 10.1c TeamOZE W3C"),
                    ("Legion_TD_11_2c-hf1_TeamOZE~2.w3x", ""),
                    ("renamed.w3x", "Legion TD"),
                }
            )
            {
                var unlisted = MapIdentityReport.OfficialName(
                    catalog,
                    sources,
                    now.AddDays(3),
                    name,
                    "",
                    [other256],
                    "This file",
                    title
                );
                Check(
                    unlisted
                        is {
                            Result: OfficialNameResult.UnrecognizedFile,
                            Name: "Legion TD",
                            Version: "",
                            Files.Count: 0
                        }
                        && MapFlagText.Fraud(unlisted.Flag)
                        && unlisted.Conclusion.Contains("SHA-256"),
                    "a supported series flags unrecognized bytes without inventing a release for " + name + " " + title
                );
            }
            Check(
                MapIdentityReport.OfficialName(
                    catalog,
                    sources,
                    now.AddDays(3),
                    "renamed.w3x",
                    "",
                    [other256],
                    "This file",
                    "|cff00ff00Legion TD|r 6.4 Team OZE"
                )
                    is { Flag: MapFlags.OlderUnsupported, Status.Version: "6.4", Files.Count: 0 },
                "a recognizable earlier claim with no known upload is unsupported"
            );
            foreach (
                var (oldName, title, version) in new[]
                {
                    ("Legion_TD_10.4_Team_OZE.w3x", "Legion TD 10.4 TeamOZE", "10.4"),
                    ("Legion_TD_10.5a_TeamOZE.w3x", "Legion TD |cffffcc0010.5a TeamOZE|r", "10.5a"),
                    ("Legion_TD_10.5b_TeamOZE (1).w3x", "Legion TD 10.5b TeamOZE", "10.5b"),
                    ("Legion_TD_10.6a_TeamOZE!.w3x", "Legion TD 10.6a TeamOZE", "10.6a"),
                    ("Legion TD 1.8 Beta 51c.w3x", "Legion TD 1.8 Beta 51c", "1.8 Beta 51c"),
                }
            )
            {
                var older = MapIdentityReport.OfficialName(
                    catalog,
                    sources,
                    now,
                    oldName,
                    "",
                    [other256],
                    "This file",
                    title
                );
                Check(
                    older.Flag == MapFlags.OlderUnsupported && older.Status?.Version == version,
                    "old unlisted versions stay unverified for " + oldName
                );
            }
            foreach (
                string disguised in new[]
                {
                    "Lеgi\u200bon ТD 11.5-beta2 TeamOZЕ",
                    "Ｌｅｇｉｏｎ\u2060ＴＤ １１.５-beta２",
                    "Le\u0301g\u00a0ion |cff00ff00T D|r 11.5-be\u200dta2 TeamOZE",
                }
            )
            {
                Check(
                    MapIdentityReport
                        .OfficialName(catalog, sources, now, "other.w3x", "", [other256], "File", disguised)
                        .Result == OfficialNameResult.DifferentHash
                        && OfficialSources.Match(sources, disguised + ".w3x", other256, now).Kind
                            == SourceKind.NameDifferentHash,
                    "disguised known releases still require matching hashes for both title and filename"
                );
            }
            Check(
                OfficialSources.Match(sources, "Legion_TD_11_2c-hf1_TeamOZE.w3x", other256, now).Status == "Fake map"
                    && OfficialSources.Match(sources, "Legion_TD_11_2c-hf1_TeamOZE.w3x", publisher256, now).Kind
                        == SourceKind.Exact,
                "the source comparison rejects an unknown series hash and still identifies renamed official bytes"
            );
            Check(
                MapIdentityReport.OfficialName(catalog, sources, now, "Legion TD 6.4.w3x", "", [], "This file").Flag
                    == MapFlags.None
                    && MapIdentityReport
                        .OfficialName(
                            catalog,
                            sources,
                            now,
                            "Legion TD 6.4.w3x",
                            other1,
                            [other256, publisher256],
                            "This file"
                        )
                        .Flag == MapFlags.None
                    && MapIdentityReport
                        .OfficialName(catalog, sources, now, "Legion TD 6.4.w3x", other1, ["invalid"], "This file")
                        .Flag == MapFlags.None
                    && MapIdentityReport
                        .OfficialName(catalog, sources, now, "Legion TD 6.4.w3x", other1, [], "This file")
                        .Result == OfficialNameResult.CannotCompare,
                "pending, ambiguous, malformed and incomparable identities cannot trigger a series verdict"
            );
            foreach (
                var (forkName, title) in new[]
                {
                    ("Legion_TD_Mega_6.4~1.w3x", "Legion TD"),
                    ("Legion TD.w3x", "|cffaa9955Legion TD Crazy|r 9.1"),
                    ("Legion TD v6.4 Mega.w3x", "Legion TD Mega"),
                    ("other.w3x", "Legion TD 12.0 Crazy"),
                    ("Legion TD 1.7 07.22 - Kopie.w3x", "Legion TD War v1.70 07.22"),
                    ("Legion-TD-Mega-4.7d_OZ3-x20Sx3-mirror.w3x", "Legion TD 4.7d OZLab Sx3M"),
                }
            )
                Check(
                    MapIdentityReport
                        .OfficialName(catalog, sources, now, forkName, "", [other256], "This file", title)
                        .Result == OfficialNameResult.None,
                    "a separate edition makes no Team OZE claim for " + forkName + " " + title
                );
            Check(
                MapIdentityReport
                    .OfficialName(catalog, sources, now, Name, "", [other256], "This file", "Legion TD Crazy 9.1")
                    .Flag != MapFlags.None,
                "a fork title cannot erase the mismatch against an exact publisher filename"
            );
            foreach (
                var title in new[]
                {
                    "Legion TD Mega 6.4",
                    "Legion TD Crazy 6.4",
                    "Other Legion TD 6.4",
                    "Legion TDM 6.4",
                    "Legion",
                }
            )
                Check(
                    MapIdentityReport
                        .OfficialName(catalog, sources, now, "Other.w3x", "", [other256], "This file", title)
                        .Flag == MapFlags.None,
                    "unrelated titles and independent editions stay outside the series check for " + title
                );
            string Standing(string sha256) => "verdict-" + sha256[..2];
            MapIdentityReport Lobby(
                string file,
                string sha1,
                OfficialSnapshot? list = null,
                FileFingerprint? inUse = null,
                DateTime? at = null
            ) => MapIdentityReport.Resolve(catalog, root, file, sha1, list ?? sources, at ?? now, Standing, inUse);

            // Nothing on disk yet: the publisher lists the name, but SHA-256 and SHA-1 cannot be compared.
            var unseen = Lobby(Listed, other1);
            Check(
                unseen.Official.Result == OfficialNameResult.CannotCompare
                    && unseen.Flags == MapFlags.None
                    && unseen.Match == null,
                "a listed name alone, with nothing to compare, raises no warning"
            );
            Check(
                unseen.Describe().Contains("can be compared once the map is downloaded")
                    && unseen.Describe().Contains("No file with the advertised hash is indexed in " + root),
                "the details say why the publisher's file cannot be compared yet"
            );

            // The verdict for an advertised map comes from its hash. File names decide nothing.
            {
                using var names = new Catalog(Path.Combine(scratch, "names.sqlite"));
                string folder = Path.Combine(scratch, "Names", "Download");
                Directory.CreateDirectory(folder);
                FileFingerprint Keep(string file, string sha1, string sha256, string? classification = null)
                {
                    string path = Path.Combine(folder, file);
                    File.WriteAllText(path, "Harmless identity fixture");
                    var stamp = Fingerprints.ReadStamp(path);
                    var fingerprint = new FileFingerprint(
                        path,
                        sha256,
                        stamp.Length,
                        stamp.LastWriteTicks,
                        stamp.Identity,
                        sha1,
                        stamp.ChangeTicks
                    );
                    names.RecordFingerprint(fingerprint);
                    if (classification != null)
                        names.Import(
                            new(
                                1,
                                [
                                    new(
                                        sha256,
                                        file,
                                        "",
                                        classification == "known_cheat" ? "fixture" : "https://example.invalid/source",
                                        classification
                                    ),
                                ]
                            )
                        );
                    return fingerprint;
                }
                var lookup = new MapReputationLookup(names, "engine", "rules", null, null, () => folder);
                (EvidencePresentation Verdict, CompactMapStatus Badge, MapIdentityReport Files) See(
                    string file,
                    string sha1
                )
                {
                    var verdict = PresentationPolicy.ForAdvertised(
                        sha1.Length == 40 ? lookup.LookupSha1(sha1) : null,
                        new()
                    );
                    return (
                        verdict,
                        CompactMapStatus.From(verdict),
                        MapIdentityReport.Resolve(names, folder, file, sha1, null, now, hash =>
                            CompactMapStatus
                                .From(PresentationPolicy.ForLocal(lookup.LookupSha256(hash), hash, new()))
                                .Caption
                        )
                    );
                }
                string legit1 = Hex('3', 40),
                    legit256 = Hex('3', 64),
                    cheat1 = Hex('4', 40),
                    cheat256 = Hex('4', 64);

                // The same file under another name, and nothing under the advertised name.
                Keep("my own copy.w3x", legit1, legit256, "trusted_release");
                var renamedOnly = See("Maps/Download/Arena.w3x", legit1);
                Check(
                    renamedOnly.Badge is { Caption: "Trusted release (Verified)", Strong: true }
                        && renamedOnly.Files.Match!.Path.EndsWith("my own copy.w3x")
                        && renamedOnly.Files.Renamed
                        && renamedOnly.Files.Flags == MapFlags.None
                        && renamedOnly.Files.SameName.Count == 0,
                    "the advertised map held under another file name is verified by its hash, with no warning"
                );

                // A local cheat and a lobby advertising the real map share the unnumbered name.
                var hacked = Keep("Arena.w3x", cheat1, cheat256, "known_cheat");
                var real = See("Maps/Download/Arena.w3x", legit1);
                Check(
                    real.Verdict.Category == MapDisplayCategory.Trusted
                        && real.Badge.Caption == "Trusted release (Verified)"
                        && real.Files.Match!.Sha256 == legit256,
                    "a local cheat that has the advertised file name says nothing about a lobby advertising another hash"
                );
                Check(
                    real.Files.Flags == MapFlags.SameNameDifferentFile
                        && real.Files.SameName is [{ } listed]
                        && listed.Path == hacked.Path
                        && listed.Standing.StartsWith("Known cheat")
                        && !MapFlagText.Serious(MapFlags.SameNameDifferentFile),
                    "that local file is listed as a different file with its own verdict, as a name warning and not an alarm"
                );
                var hostedCheat = See("Maps/Download/Arena.w3x", cheat1);
                Check(
                    hostedCheat.Verdict.Category == MapDisplayCategory.KnownCheat
                        && hostedCheat.Badge.Caption == "Known cheat (Verified)"
                        && hostedCheat.Files.Match!.Path == hacked.Path,
                    "a lobby advertising the cheat's hash is a cheat lobby whatever file name it advertises"
                );

                // A file under the advertised name, and nothing on this computer with the advertised hash.
                string absent1 = Hex('5', 40);
                var nameOnly = See("Maps/Download/Arena.w3x", absent1);
                Check(
                    nameOnly.Verdict.Category == MapDisplayCategory.Unknown
                        && nameOnly.Badge.Caption == "Unknown map"
                        && nameOnly.Files.Match == null
                        && nameOnly.Files.Flags == MapFlags.SameNameDifferentFile,
                    "an unknown advertised hash stays unknown when a file of that name exists, cheat or not"
                );
                var noHash = See("Maps/Download/Arena.w3x", "");
                Check(
                    noHash.Verdict.Category == MapDisplayCategory.Unknown
                        && noHash.Files.Flags == MapFlags.None
                        && noHash.Files.Match == null
                        && noHash.Files.SameName.Count == 1,
                    "with no advertised hash there is no verdict and no warning: the file of that name is only listed"
                );

                // The file is deleted: the hash is still known, and nothing is held.
                File.Delete(Path.Combine(folder, "my own copy.w3x"));
                names.ForgetLocation(Path.Combine(folder, "my own copy.w3x"));
                var deleted = See("Maps/Download/Arena.w3x", legit1);
                Check(
                    deleted.Badge is { Caption: "Trusted release (Advertised)", Strong: false }
                        && deleted.Verdict.Category == MapDisplayCategory.Trusted
                        && deleted.Verdict.Sha256 == null
                        && deleted.Files.Match == null,
                    "a hash known from a file no longer here is trusted as advertised, not as verified"
                );

                // The game is using a file that does not have the advertised hash.
                var misused = MapIdentityReport.Resolve(
                    names,
                    folder,
                    "Maps/Download/Arena.w3x",
                    legit1,
                    null,
                    now,
                    _ => "Known cheat (Verified)",
                    hacked
                );
                Check(
                    misused.Flags.HasFlag(MapFlags.NotTheAdvertisedFile)
                        && MapFlagText.Serious(MapFlags.NotTheAdvertisedFile)
                        && misused.InUseStanding == "Known cheat (Verified)"
                        && misused
                            .Describe()
                            .Contains(
                                "SHA-1 "
                                    + cheat1
                                    + "\n      SHA-256 "
                                    + cheat256
                                    + "\n      Verdict: Known cheat (Verified)"
                            ),
                    "a file in use that is not the advertised one is the serious warning, and is shown with its own verdict"
                );
                var outside = new MapReputationLookup(names, "engine", "rules", null, null, () =>
                    Path.Combine(scratch, "Elsewhere")
                );
                Check(
                    outside.LookupSha1(cheat1).Held == null && lookup.LookupSha1(cheat1).Held?.Path == hacked.Path,
                    "only a file inside the maps folder counts as held"
                );
            }

            // Before joining, the publisher's file is on disk and the listing advertises its name with a different hash.
            var official = Put(Name, publisher1, publisher256);
            var before = Lobby(Listed, other1);
            Check(
                before.Official.Result == OfficialNameResult.DifferentHash
                    && before.Flags == (MapFlags.OfficialNameDifferentHash | MapFlags.SameNameDifferentFile),
                "a listing with an official name and another hash is flagged before joining, by SHA-1 against the publisher's file on disk"
            );
            Check(
                before.Match == null
                    && before.Collision
                    && before.ConflictingFile!.Path == official.Path
                    && before.SameHash.Count == 0
                    && before.SameName is [{ Standing: "verdict-11" } only]
                    && only.Path == official.Path,
                "the same-named local file is named as a different file, with its own verdict, and is never the lobby's map"
            );
            string text = before.Describe();
            Check(
                text.Contains("Advertised by the host\n  File name: " + Name + "\n  SHA-1: " + other1)
                    && text.Contains(
                        "Same name, different hash (not the advertised file):\n    "
                            + official.Path
                            + "\n      SHA-1 "
                            + publisher1
                            + "\n      SHA-256 "
                            + publisher256
                            + "\n      Verdict: verdict-11"
                    )
                    && text.Contains("Publisher (" + OfficialSources.LegionPage)
                    && text.Contains(
                        "Found by: file name\n  Lists "
                            + Name
                            + " as v11.5-beta2\n    SHA-256 "
                            + publisher256
                            + "\n    SHA-1 "
                            + publisher1
                            + " (from the publisher's file hashed on this computer)"
                    )
                    && text.Contains("SHA-256: not known: Warcraft advertises SHA-1 only")
                    && text.Contains("Publisher list read ")
                    && text.Contains("This alone does not show cheat content."),
                "the details label the advertised name and hash, the local file of that name, and the publisher's entry"
            );

            // After joining: Warcraft saved the lobby's map as "~1".
            var saved = Put("Legion_TD_11.5-beta2_Team_OZE~1.w3x", other1, other256);
            foreach (string asked in new[] { Listed, saved.Path })
            {
                var joined = Lobby(asked, other1);
                Check(
                    joined.Match?.Path == saved.Path
                        && joined.Renamed
                        && joined.SameHash is [{ Sha256: var sha256 }]
                        && sha256 == other256
                        && joined.Flags == (MapFlags.OfficialNameDifferentHash | MapFlags.SameNameDifferentFile)
                        && joined.ConflictingFile!.Path == official.Path,
                    "the saved ~1 copy is the lobby's map and both warnings stay, asked by "
                        + (asked == Listed ? "the listing's name" : "the saved path")
                );
                Check(
                    joined.Official.Conclusion.Contains("SHA-256 of the copy on this computer")
                        && joined
                            .Describe()
                            .Contains(
                                "Same hash as advertised (this is the lobby's map):\n    "
                                    + saved.Path
                                    + "\n      SHA-1 "
                                    + other1
                                    + "\n      SHA-256 "
                                    + other256
                                    + "\n      Verdict: verdict-22"
                            )
                        && joined.Describe().Contains("SHA-256: " + other256 + " (from the copy on this computer)"),
                    "once downloaded, the comparison is by SHA-256 and the details name the file that is the lobby's map"
                );
            }
            Check(
                Lobby(Listed, other1, inUse: official) is { WrongFileInUse: not null } wrong
                    && wrong.Flags.HasFlag(MapFlags.NotTheAdvertisedFile)
                    && wrong
                        .Describe()
                        .Contains("In use by Warcraft III, and not the advertised file:\n    " + official.Path)
                    && Lobby(Listed, other1, inUse: saved).WrongFileInUse == null,
                "a file Warcraft holds open is flagged only when it is not the advertised file"
            );

            // A later lobby for the real release, with that leftover ~1 copy still on disk.
            var genuine = Lobby(Listed, publisher1);
            Check(
                genuine.Official.Result == OfficialNameResult.Match
                    && genuine.Flags == MapFlags.None
                    && genuine.Match?.Path == official.Path
                    && !genuine.Renamed
                    && genuine.SameName is [{ } leftover]
                    && leftover.Path == saved.Path,
                "the publisher's own file is not flagged because a differently-hashed ~1 copy lingers; the copy is still listed"
            );

            // A saved path may have a download suffix even when the lobby's verified bytes are now
            // under the unnumbered name. Every numbered leftover belongs only in the file list.
            {
                const string release = "Fixture_Crossing.w3x";
                string exact1 = Hex('b', 40),
                    exact256 = Hex('b', 64);
                var list = new OfficialSnapshot(now, [Release(release, exact256)]);
                var firstFolder = Directory.CreateDirectory(Path.Combine(root, "A-fixture")).Name;
                var lastFolder = Directory.CreateDirectory(Path.Combine(root, "Z-fixture")).Name;
                var numbered = new List<FileFingerprint>();
                foreach (int n in new[] { 3, 1, 4, 2 })
                {
                    char digit = (char)('5' + n);
                    string folder = n == 4 ? firstFolder : lastFolder;
                    numbered.Add(
                        Put(Path.Combine(folder, $"Fixture_Crossing~{n}.w3x"), Hex(digit, 40), Hex(digit, 64))
                    );
                }
                var exact = Put(Path.Combine(lastFolder, release), exact1, exact256);
                foreach (string path in numbered.Select(f => f.Path).Append(exact.Path))
                {
                    var report = Lobby(path, exact1, list);
                    Check(
                        report.Official.Result == OfficialNameResult.Match
                            && report.Flags == MapFlags.None
                            && report.File == release
                            && report.Match?.Path == exact.Path
                            && report.SameName.Count == numbered.Count
                            && numbered.All(f =>
                                report.SameName.Any(copy => copy.Path == f.Path && copy.Sha256 == f.Sha256)
                            ),
                        "numbered leftovers are listed without a warning on the official map for "
                            + Path.GetFileName(path)
                    );
                }
                var used = numbered[0];
                Check(
                    Lobby(used.Path, exact1, list, inUse: used)
                        is { Flags: MapFlags.NotTheAdvertisedFile, WrongFileInUse: var wrongFile }
                        && wrongFile == used,
                    "only a checked file in use can turn a numbered leftover into a wrong-file warning"
                );
                var other = Put(Path.Combine(firstFolder, release), other1, other256);
                foreach (string path in new[] { exact.Path, other.Path, used.Path })
                {
                    var report = Lobby(path, exact1, list);
                    Check(
                        report.Flags == MapFlags.SameNameDifferentFile
                            && report.Official.Result == OfficialNameResult.Match
                            && report.Match?.Path == exact.Path
                            && report.ConflictingFile?.Path == other.Path,
                        "a genuine unnumbered conflict in another folder remains a local name warning for "
                            + Path.GetFileName(path)
                    );
                }
            }

            // What can and cannot be concluded.
            Check(
                Lobby(Listed, other1, at: now.AddDays(2))
                    is { Official: { Result: OfficialNameResult.DifferentHash, Stale: true } } old
                    && old.Flags.HasFlag(MapFlags.OfficialNameDifferentHash)
                    && old.Describe().Contains("over a day old")
                    && !Lobby(Listed, other1).Official.Stale
                    && Lobby(Listed, publisher1, at: now.AddDays(30)).Official.Result == OfficialNameResult.Match,
                "a publisher list more than a day old still flags a different hash and still recognises its own file; the details say how old it is"
            );

            // The map's own name, as the game shows it, also says which release it claims to be.
            Check(
                OfficialSources.NamedLike(sources, "Legion TD |cffFFcc0011.5-beta2 Team OZE|r").Length == 1
                    && OfficialSources.NamedLike(sources, "legion td 11.5-beta2").Length == 1
                    && OfficialSources.NamedLike(sources, "Legion TD").Length == 0
                    && OfficialSources.NamedLike(sources, "Legion TD 11.5-beta").Length == 0
                    && OfficialSources.NamedLike(sources, "Legion TD 11.5-beta2 Team OZE extra").Length == 0
                    && OfficialSources.NamedLike(sources, "").Length == 0,
                "a map name claims a release when it gives the release's words in order, at least through the version"
            );
            MapIdentityReport Named(string file, string sha1, string mapName) =>
                MapIdentityReport.Resolve(catalog, root, file, sha1, sources, now, Standing, null, mapName);
            var renamedFile = Named(
                "Maps/Download/totally different.w3x",
                other1,
                "Legion TD |cffFFcc0011.5-beta2 Team OZE|r"
            );
            Check(
                renamedFile.Official is { Result: OfficialNameResult.DifferentHash, By: "map name" }
                    && renamedFile.Flags.HasFlag(MapFlags.OfficialNameDifferentHash)
                    && renamedFile.MapName == "Legion TD 11.5-beta2 Team OZE"
                    && renamedFile.Describe().Contains("Map name: Legion TD 11.5-beta2 Team OZE")
                    && renamedFile.Describe().Contains("Found by: map name"),
                "a map that calls itself an official release is flagged by its map name, whatever its file is called, before any scan"
            );
            Check(
                Named(Listed, other1, "Legion TD 11.5-beta2 Team OZE").Official.By == "file name and map name"
                    && Named("Maps/Download/renamed.w3x", publisher1, "Legion TD 11.5-beta2").Official.Result
                        == OfficialNameResult.Match
                    && Named("Maps/Download/renamed.w3x", publisher1, "Legion TD 11.5-beta2").Flags == MapFlags.None
                    && Named("Maps/Download/Unlisted.w3x", other1, "Some other map 1.0").Official.Result
                        == OfficialNameResult.None,
                "the publisher's own file under another file name is not flagged, and a name no publisher uses is not checked"
            );
            Check(
                MapFlagText.Suspicious(MapFlags.OfficialNameDifferentHash)
                    && !MapFlagText.Suspicious(MapFlags.SameNameDifferentFile)
                    && !MapFlagText.Suspicious(MapFlags.NotTheAdvertisedFile)
                    && MapFlagText.Label(MapFlags.OfficialNameDifferentHash)
                        == "Hash verification failed! · No matching official release",
                "a failed hash check covers both a release and a series claim"
            );
            Check(
                Lobby(Listed, other1, new OfficialSnapshot(now, [Release(Name, "")])).Official.Result
                    == OfficialNameResult.CannotCompare,
                "a release without a published hash cannot be compared"
            );
            Check(
                Lobby("Maps/Download/Unlisted.w3x", other1).Official.Result == OfficialNameResult.None,
                "a name no publisher lists is not checked against one"
            );
            Check(
                Lobby(Listed, "") is { Collision: false, Match: null, Flags: MapFlags.None } unhashed
                    && unhashed.SameName.Count == 2
                    && unhashed.Describe().Contains("SHA-1: not available")
                    && unhashed.Describe().Contains("Files with this name:"),
                "without an advertised hash no file is called different; files of that name are only listed"
            );
            catalog.Import(
                new(
                    1,
                    [new(other256, "Locally accepted build", "", "https://example.invalid/source", "personal_trust")]
                )
            );
            Check(
                Lobby(Listed, other1) is { Official.Result: OfficialNameResult.DifferentHash } trusted
                    && trusted.Flags.HasFlag(MapFlags.OfficialNameDifferentHash)
                    && trusted.Official.Conclusion.Contains("SHA-256"),
                "a personal trust decision cannot authenticate a false publisher claim"
            );

            // Builds recorded in LobbyWatch stand in for the publisher's file when it is not on disk.
            var pinned = LegionReplayMaps.Supported.First(p => p.Version == "11.5-beta2");
            var pinnedList = new OfficialSnapshot(now, [Release("Pinned_Name.w3x", pinned.Sha256)]);
            Check(
                MapIdentityReport
                    .OfficialName(catalog, pinnedList, now, "Pinned_Name.w3x", pinned.Sha1, [Hex('4', 64)], "This file")
                    .Result == OfficialNameResult.DifferentHash,
                "a recorded Warcraft SHA-1 cannot override a different local SHA-256"
            );
            var repeatedDigest = new OfficialSnapshot(
                now,
                [Release(Name, publisher256, "v1"), Release(Name, publisher256, "v2")]
            );
            Check(
                MapIdentityReport
                    .OfficialName(catalog, repeatedDigest, now, Name, "", [Hex('4', 64)], "This file")
                    .Result == OfficialNameResult.DifferentHash,
                "two releases listing the same digest still identify a different local file"
            );
            Check(
                Lobby("Maps/Download/Pinned_Name.w3x", Hex('3', 40), pinnedList).Official.Result
                    == OfficialNameResult.DifferentHash
                    && Lobby("Maps/Download/Pinned_Name.w3x", pinned.Sha1, pinnedList).Official.Result
                        == OfficialNameResult.Match,
                "a recorded build's SHA-1 lets an advertised hash be compared with nothing downloaded"
            );
            var hf9 = LegionReplayMaps.Supported.Where(p => p.Version == "11.4c-hf9").ToArray();
            var replaced = new OfficialSnapshot(
                now,
                [Release("Legion_TD_11.4c-hf9_Team_OZE.w3x", hf9[1].Sha256, "v11.4c-hf9")]
            );
            Check(
                Lobby("Maps/Download/Legion_TD_11.4c-hf9_Team_OZE.w3x", hf9[0].Sha1, replaced).Official.Result
                    == OfficialNameResult.Match
                    && OfficialSources.Match(replaced, "Legion_TD_11.4c-hf9_Team_OZE.w3x", hf9[0].Sha256, now).Kind
                        == SourceKind.Exact,
                "the first hf9 upload is still the publisher's file after the publisher replaced it"
            );

            // A publisher replacing a file is remembered from then on.
            var kept = OfficialSources.KeepReplaced(
                [Release("Re.w3x", Hex('a', 64), "v2"), Release("Gone.w3x", Hex('c', 64), "v1")],
                [Release("Re.w3x", Hex('b', 64), "v2")]
            );
            Check(
                kept.Count == 2
                    && kept.Single(r => r.Sha256 == Hex('a', 64)).Superseded
                    && !kept.Single(r => r.Sha256 == Hex('b', 64)).Superseded,
                "a replaced upload is kept and marked; a release the publisher removed is not"
            );
            var withdrawnFile = Release("Legion_TD_11.5-beta4_Team_OZE.w3x", Hex('d', 64), "v11.5-beta4");
            var withdrawn = OfficialSources.UpdatedList(new(now, [withdrawnFile]), sources.Releases, now);
            var refreshed = OfficialSources.UpdatedList(withdrawn, sources.Releases, now);
            var caution = MapIdentityReport.OfficialName(
                catalog,
                refreshed,
                now,
                withdrawnFile.Name,
                "",
                [withdrawnFile.Sha256],
                "This file"
            );
            Check(
                caution.Withdrawn
                    && !MapFlagText.Fraud(caution.Flag)
                    && !refreshed.AllReleases.Contains(withdrawnFile)
                    && OfficialSources.Match(refreshed, withdrawnFile.Name, withdrawnFile.Sha256, now).Kind
                        == SourceKind.ManualOnly,
                "withdrawal survives repeated refresh without granting trust or a fake-map warning"
            );
            var returned = OfficialSources.UpdatedList(refreshed, [.. sources.Releases, withdrawnFile], now);
            Check(
                returned.Withdrawn.Count == 0 && returned.AllReleases.Contains(withdrawnFile),
                "returning release clears the withdrawal"
            );
            Check(
                OfficialSources.UpdatedList(refreshed, [withdrawnFile], now).Withdrawn.SequenceEqual(sources.Releases),
                "a different withdrawal on the same refresh retains its own evidence"
            );
            var replacementFile = withdrawnFile with { Sha256 = Hex('e', 64) };
            var restored = OfficialSources.UpdatedList(refreshed, [.. sources.Releases, replacementFile], now);
            Check(
                MapIdentityReport
                    .OfficialName(catalog, restored, now, withdrawnFile.Name, "", [withdrawnFile.Sha256], "This file")
                    .Withdrawn
                    && OfficialSources.Match(restored, withdrawnFile.Name, withdrawnFile.Sha256, now).Kind
                        == SourceKind.ManualOnly
                    && OfficialSources.Match(restored, withdrawnFile.Name, replacementFile.Sha256, now).Kind
                        == SourceKind.Exact
                    && OfficialSources.Match(restored, withdrawnFile.Name, Hex('f', 64), now).Kind
                        == SourceKind.NameDifferentHash,
                "a replacement after a gap neither condemns the old bytes nor excuses a third file"
            );
            var definitions = ReviewedDefinitions.Bundled.Value;
            string warned = definitions.Entries.First(entry => entry.Classification == "known_cheat").Sha256;
            var reviewed = restored with
            {
                Definitions = definitions,
                Withdrawn = [withdrawnFile with { Sha256 = warned }],
            };
            Check(
                OfficialSources.Match(reviewed, withdrawnFile.Name, warned, now).Kind == SourceKind.ReviewedCheat,
                "a signed warning still overrides a withdrawn upload"
            );
            var after = new OfficialSnapshot(now, kept);
            Check(
                OfficialSources.Match(after, "Re.w3x", Hex('a', 64), now) is { Kind: SourceKind.Exact } earlier
                    && earlier.Detail.Contains("since replaced")
                    && OfficialSources.Match(after, "Re~1.w3x", Hex('d', 64), now).Kind == SourceKind.NameDifferentHash
                    && OfficialSources.Match(after, "Re.w3x", Hex('d', 64), now.AddDays(2)).Kind
                        == SourceKind.NameDifferentHash
                    && OfficialSources.Match(after, "Else.w3x", Hex('d', 64), now).Kind == SourceKind.None,
                "the publisher comparison answers with a kind, and matches a saved ~1 copy by its released name"
            );

            // Two identities behind one SHA-1: nothing is selected.
            Put("Twin.w3x", Hex('4', 40), Hex('4', 64));
            Put("Twin-b.w3x", Hex('4', 40), Hex('5', 64));
            Check(
                Lobby("Maps/Download/Twin.w3x", Hex('4', 40))
                    is { Ambiguous: true, Match: null, SameHash.Count: 2 } twin
                    && twin.Describe().Contains("more than one file identity"),
                "an ambiguous SHA-1 selects no file and says so"
            );
            var twinCopy = Put("Twin~1.w3x", Hex('4', 40), Hex('4', 64));
            var localTwin = catalog.Location(Path.Combine(root, "Twin.w3x"))!;
            foreach (var selected in new[] { localTwin, localTwin with { Sha1 = "" } })
                Check(
                    MapIdentityReport
                        .ForFile(catalog, root, selected)
                        .SameHash.Select(c => c.Path)
                        .SequenceEqual([twinCopy.Path]),
                    "a selected local file groups only matching SHA-256 contents, even when its saved row omits SHA-1"
                );

            // A plain local file.
            var file = MapIdentityReport.ForFile(catalog, root, saved, sources, now, Standing);
            Check(
                file.Official.Result == OfficialNameResult.DifferentHash,
                "local file view preserves the false release claim despite personal trust"
            );
            var cheat = Put("Legion_TD_11.5-beta2_Team_OZE~2.w3x", Hex('6', 40), Hex('6', 64));
            catalog.Import(new(1, [new(cheat.Sha256, "Fixture cheat", "", "fixture", "known_cheat")]));
            var flagged = MapIdentityReport.ForFile(catalog, root, cheat, sources, now, Standing);
            Check(
                flagged.Flags == MapFlags.OfficialNameDifferentHash
                    && flagged.SameName.Count == 2
                    && !flagged.Advertised
                    && flagged.Describe().Contains("Same name, different hash:")
                    && flagged.Describe().Contains("This file is not one the publisher lists under this name"),
                "a known cheat that borrows an official name keeps the name warning beside its verdict"
            );
            Check(
                MapIdentityReport.ForFile(catalog, root, official, sources, now, Standing)
                    is { Flags: MapFlags.None, Official.Result: OfficialNameResult.Match },
                "the publisher's file is not flagged"
            );

            // A namesake may identify a supported series only through its embedded title.
            string alternatePath = Path.Combine(root, "Fixture alternate name.w3x");
            var header = new byte[512];
            "HM3W"u8.CopyTo(header);
            "|cffff0000Legion TD|r 6.4 Team OZE"u8.CopyTo(header.AsSpan(8));
            File.WriteAllBytes(alternatePath, header);
            LocalMapInventory.Read(catalog, alternatePath, root);
            var alternate = Fingerprints.Hash(alternatePath).GetAwaiter().GetResult();
            catalog.RecordFingerprint(alternate);
            string Label(string digest, MapFlags flags) =>
                MapFlagText.Fraud(flags) ? MapFlagText.Fraudulent : Standing(digest);
            var held = MapIdentityReport.Resolve(
                catalog,
                root,
                "Other.w3x",
                alternate.Sha1,
                sources,
                now,
                flaggedStanding: Label
            );
            var namesake = MapIdentityReport.Resolve(
                catalog,
                root,
                "Other.w3x",
                publisher1,
                sources,
                now,
                mapName: "Legion TD 6.4 Team OZE",
                flaggedStanding: Label
            );
            Check(
                held.Official.Flag == MapFlags.OlderUnsupported
                    && held.SameHash is [{ Flags: MapFlags.OlderUnsupported }]
                    && namesake.SameName
                        is [{ SameMapTitle: true, SameFileName: false, Flags: MapFlags.OlderUnsupported }]
                    && !MapFlagText.Fraud(namesake.Flags),
                "a renamed file retains its own title-based verdict without assigning it to a different lobby digest"
            );

            // The name query must not treat SQL wildcards in a file name as wildcards.
            Put("a_b.w3x", Hex('7', 40), Hex('7', 64));
            Put("aXb.w3x", Hex('8', 40), Hex('8', 64));
            Put("a_b~1.w3x", Hex('9', 40), Hex('9', 64));
            Check(
                catalog
                    .LocationsReleased("a_b.w3x")
                    .Select(f => Path.GetFileName(f.Path))
                    .Order()
                    .SequenceEqual(["a_b.w3x", "a_b~1.w3x"])
                    && catalog.Sha1For(Hex('7', 64)).SequenceEqual([Hex('7', 40)]),
                "files are found by released name exactly, and a SHA-256 leads back to its SHA-1"
            );
            File.Delete(official.Path);
            Check(
                Lobby(Listed, other1) is { Collision: false } gone && gone.SameName.All(f => f.Path != official.Path),
                "a deleted file is no longer reported"
            );
        }
        finally
        {
            try
            {
                Directory.Delete(scratch, true);
            }
            catch (IOException) { }
        }
        Console.WriteLine($"{checks} map identity checks passed.");
    }
}
