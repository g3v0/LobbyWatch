# How LobbyWatch works

LobbyWatch is a Windows Forms application. The UI coordinates live observation and file checks. The Core library evaluates evidence and owns persistent data. Two libraries under `library/` provide Warcraft readers and MPQ archive access. Both build from source in `LobbyWatch.slnx`.

## Where to start

| Task | Entry points in the source tree |
| --- | --- |
| Follow menu activity | `library/Wc3.SimpleApi/` and `monitor/Core/Observation/MenuObserver.cs` |
| Connect a selected map to a local file | `monitor/App/MapMonitor/MapActivity.cs`, `MapDiscovery.cs` and `monitor/Core/MapVerification/MapIdentityReport.cs` |
| Evaluate a file or lobby hash | `monitor/Core/MapVerification/MapReputation.cs`, `OfficialSources.cs` and `ReviewedDefinitions.cs` |
| Review files and approve changes | `monitor/App/LocalMaps/MapReviewForm*.cs` and `monitor/Core/MapFiles/MapFolderReview*.cs` |
| Render the main monitor, roster and first-run guide | `monitor/App/Shell/MainForm*.cs`, `monitor/App/MapMonitor/QuickRosterControl.cs` and `GettingStartedControl.cs` |
| Browse map releases and indexed copies | `monitor/App/MapMonitor/MainForm.CatalogBrowser.cs` handles filters, selection and background lookups. `monitor/App/Controls/EvidenceView.cs` lays out the selected entry. |
| Maintain sources and the SQLite catalog | `monitor/Core/Catalog/MapCatalogs*.cs` and `Catalog*.cs` |
| Follow a match and review evidence | `monitor/App/Matches/`, `monitor/Core/Matches/` and `monitor/Core/Replays/` |
| Check, install or roll back an app release | `monitor/App/Settings/*Updates.cs`, `monitor/Core/Updates/` and `monitor/App/Program.cs` |

## From a listing to a verdict

1. `MenuObserver` combines events from the local menu connection with optional, build-specific readers. A listing belongs to one connection, listing ID and generation. A joined room has its own lifetime. A late filename or roster update does not start a second visit.
2. The highlighted row, advertised SHA-1 and visible row positions refresh independently. A row that disappears or changes identity loses its association. Create Game uses a selected file under the configured Maps folder.
3. The app combines lobby information, file events and open-file observations to find candidates. It hashes stable local files and records SHA-1 and SHA-256 together. The advertised listing, joined room and file opened by Warcraft can differ.
4. `MapReputationLookup` checks exact hashes against available evidence. A known cheat takes priority over trust. A publisher mismatch can flag a false claim without identifying cheat content. A matching name alone cannot verify a file.
5. The UI keeps advertised and locally verified evidence separate. A manual folder check uses the same reputation rules. File actions recheck identity after confirmation.

The WinForms thread owns the current view and file discovery. `MenuObserver` serializes state transitions. Background results must still match the relevant observation when they return. `Catalog` serializes SQLite access, while the settings and match stores manage separate files.

## Match evidence

Monitoring can record a two-team game without a replay. A roster establishes who played. An attributable game result, a supported final scoreboard or a user decision can establish the outcome. A matching replay may add evidence. Historical import and online recovery are separate actions.

`MatchHistoryStore` saves observations, imported evidence and reviews. `MatchLedger` derives records from that history. The map’s standing determines whether the result counts. The team result, an individual player’s departure, personal outcome and reported ELO can differ. Player notes and personal ratings never determine map identity or game outcomes.

## Windows distribution

| File | Role |
| --- | --- |
| `LobbyWatch.exe` | App host bound to `runtime\LobbyWatch.dll`. The adjacent directory contains the self-contained .NET runtime. |
| `runtime\LobbyWatch.Cli.exe` | Folder reports, source checks and manual Legion recovery |
| `runtime\LobbyWatch.HandleProbe.exe` | Open-file queries for the monitor |
| `runtime\LobbyWatch.MapReader.exe` | Native AOT helper for untrusted MPQ metadata and artwork. It receives read-only file handles and runs with restricted access. A reader failure leaves file hashing available. |

Development builds include test and capture commands. `LobbyWatchDistribution=true` excludes the UI fixtures. `tools/build_package.py` publishes the executables, checks the file inventory and writes the ZIP and SHA-256 manifest.

## Two update paths

- **Map definitions.** Core embeds a signed catalog and its public key. `OfficialSources` checks catalog updates, retains verified data offline and keeps publisher feeds separate from personal decisions. A community subscription cannot authorize an app update.
- **Application.** `AppReleases` verifies the signed Windows release list. `AppUpdateSession` stages an approved download and checks its size and SHA-256. On normal exit, `PortableUpdates` verifies the manifest and files in a new directory under `LobbyWatch.updates`. The original launcher forwards to the active installation. The new app acknowledges startup when its main window appears. Rollback changes which installation runs and leaves the profile in place.

See [Contributing](../CONTRIBUTING.md) for builds and tests, [game and network access](WHAT_LOBBYWATCH_READS.md) for data boundaries and the [user guide](USER_GUIDE.md#where-your-data-lives) for storage and backups.
