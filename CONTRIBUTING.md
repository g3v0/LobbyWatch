# Contributing to LobbyWatch

LobbyWatch is a Windows companion for Warcraft III custom games built with .NET 10 Windows Forms. It follows the current lobby, checks local map files against publisher releases and reviewed hashes, and keeps private player notes and match records.

Open `LobbyWatch.slnx` to work on the app. Windows releases start from `LobbyWatch.exe`. Current builds use `%LOCALAPPDATA%\LobbyWatch` so upgrades preserve settings, notes and history.

## Project boundaries

Changes that cross these boundaries will not be merged:

- **Read-only toward the game.** LobbyWatch opens Warcraft III and its embedded browser processes with query and read access only. It reads bounded memory regions, lists open file handles through `LobbyWatch.HandleProbe.exe`, and reads map and replay files. It never writes to game memory, injects code, or automates keyboard/mouse input.
- **Receive-only on the menu socket.** LobbyWatch connects to the game’s loopback menu WebSocket and only listens—it sends no application messages.
- **One pinned game build.** Live memory readers are pinned to a single verified Warcraft III build (`3.0.1.24371` in `NativeBuildProfile.SupportedVersion`). On any other build, those readers stop cleanly and never guess. File checks, **Local maps**, and replay imports remain build-independent.
- **Network destinations.** The [security policy](SECURITY.md) lists remote services and transferred data. Keep automatic definition checks independent of user-approved app installs. Ordinary replay imports stay offline. Manual recovery requires confirmation for each request.
- **Privacy.** Use fictional players and synthetic paths in examples and fixtures. Describe any new network destination in the pull request and update the user guide and security policy.

## Repository layout

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the full component map, identity rules, and concurrency model.

| Path | Purpose |
| --- | --- |
| `monitor/App` | WinForms UI and application workflows (`MainForm` split across feature folders) |
| `monitor/Core` | Verification, SQLite catalog, observation policy, storage, replay import, match ledger |
| `monitor/Tests` | Console offline test harness (invoked via `tools/run_offline_tests.py`, not `dotnet test`) |
| `monitor/Cli`, `monitor/HandleProbe` | Folder review, publisher checks and replay recovery in `LobbyWatch.Cli.exe`, plus the open-handle helper |
| `library/Wc3.SimpleApi` | Receive-only game observation and bounded readers |
| `library/Wc3.Mpq`, `monitor/MapReader` | Read-only MPQ library and isolated metadata and artwork reader |
| `definitions` | Signed reviewed-map catalog (`releases.json`, `bundled.json`, `public-key.der`) |
| `contracts` | Local interface documentation and `catalog.schema.json` |
| `tools` | Packaging, offline/UI test runners, hidden-desktop UI capture, doc checks |
| `docs` | User guide, release notes, and architecture ([documentation index](docs/README.md)) |

## Follow a map through the code

| Question | Start here | Offline suite |
| --- | --- | --- |
| Which copy should the user keep? | `monitor/Core/MapFiles/MapFolderReview.cs` groups files by hash. `OrderCopies` picks a preferred copy and `ClassifyCopy` decides how to label each file. | `mpq` |
| What happens when the user confirms a change? | `monitor/App/LocalMaps/MapReviewForm.cs` displays the findings. `monitor/Core/MapFiles/MapFolderReview.Actions.cs` rechecks the file before making a change. | `mpq` |
| Does the map match its advertised identity? | `monitor/Core/MapVerification/MapIdentityReport.cs` resolves the advertised hash to local copies. `CompareName` checks claims made by the filename and the map title independently. | `map-identity` |
| How does a highlight become a selection? | `monitor/Core/Observation/MenuObserver.cs` checks that the same connection and view are active before accepting a result. | `selection-integration` |

See `monitor/Tests/Maps/MapFolderReviewTests.cs` and `monitor/Tests/Maps/MapIdentityTests.cs` for examples. Pass the suite name to `--suite` after building.

## Build and test

Build on Windows 10/11 (x64) with the .NET SDK pinned in `global.json` and Python 3.12+. NuGet restores the pinned WebView2 SDK. Only the Hive window needs the Microsoft Edge WebView2 Runtime. Both libraries build directly from this solution. The desktop package does not require separate library releases.

The [Windows packaging tool](#windows-package) sets `LobbyWatchDistribution=true` to omit desktop test commands and sample capture code.

Build first, then run the checks that cover your change. Each local runner shows its plan and waits for `RUN`. Use a fresh output folder for each invocation. For a focused run, add `--suite selection-integration` to the offline command or `--suite review` to the UI command. Omitting `--suite` runs all default suites. Run one job at a time and use Ctrl+C to stop.

```powershell
dotnet build LobbyWatch.slnx -c Release
python tools/fetch_dependencies.py
$results = Join-Path $env:TEMP ("LobbyWatch-" + [guid]::NewGuid())
python tools/run_offline_tests.py monitor/Tests/bin/Release/net10.0-windows "$results/offline"
python tools/run_ui_checks.py monitor/App/bin/Release/net10.0-windows "$results/ui"
python tools/capture_ui.py monitor/App/bin/Release/net10.0-windows "$results/captures"
```

- Always pass a **new, empty output directory** as the second argument to the offline and UI runners.
- `tools/fetch_dependencies.py` verifies pinned development downloads under `.dependencies/`. The desktop ZIP runs without Python or a separate .NET install.

The Python and documentation checks can run independently.

```powershell
python -m unittest discover -s tools -p "test_*.py" -v
python tools/check_docs.py
```

## Windows package

The app, CLI and handle helper share the self-contained Windows x64 runtime. Publishing the standalone map reader also requires the Visual Studio **Desktop development with C++** workload and the Windows SDK. See [Microsoft’s Native AOT prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites).

Use a new output directory. The packaging tool publishes all four executables, checks the allowed files and creates the ZIP and manifest.

```powershell
$version = ([xml](Get-Content -Raw Directory.Build.props)).Project.PropertyGroup.Version
python tools/build_package.py --output "dist/LobbyWatch-v$version"
```

The default fixtures run without Warcraft III or your profile. The optional `--state` capture argument copies an explicitly selected profile. Keep those images private. Use synthetic fixtures for any screenshots in a pull request.

## UI tools run on a hidden desktop

`tools/run_ui_checks.py` and `tools/capture_ui.py` use a separate hidden Windows desktop. Hardware, sound and input effects can still interfere with other activities.

- Always run UI checks through these runners instead of launching `LobbyWatch.exe` directly in tests.
- Any new tool that opens a window must run through `hidden_desktop.run`.

Inspect the PNGs from `tools/capture_ui.py` before sharing a UI change. Offscreen checks can miss issues with native controls.

## GitHub releases

The public repository contains all the source needed to build LobbyWatch. Windows CI checks [C# formatting](#c-readability-and-formatting), builds the solution and runs tests for pull requests and pushes to `main`. To prepare a release, review the version in `Directory.Build.props` and update `docs/RELEASE_NOTES.md`. The release notes double as the GitHub release description. Add the user-visible changes for each public release above the installation instructions, then record the version in `CHANGELOG.md`.

A matching `v<version>` tag triggers `.github/workflows/release.yml`. The Windows job builds the tagged source, runs offline suites and packages the app. A separate job checks the tag and file hashes and creates a draft with the Windows ZIP, its SHA-256 checksum and the package manifest. Tags ending in `-rc.<number>` produce prerelease drafts. GitHub supplies the source archives for the tag.

Review the draft and the exact ZIP before publishing. In-app delivery uses a separately signed release list. The build needs no signing key. The signed map catalog updates independently.

## Code that redraws on a timer

The dashboard, Players, Matches, Custom games, Game status, and Match review refresh every second. **An idle refresh must never visibly disturb the screen** (open dropdowns stay open; selected rows stay selected):

- **One writer per property per refresh.** Compute the final value first, then assign once (`RenderHistoryChrome` is the pattern).
- **Guard whole renders by input.** Compare the new view model against the last rendered snapshot and return early (`RenderHighlightedStatus`, `StatusDisplayForm.Render`, `MatchOverview.Show`).
- **Never rebuild lists unnecessarily.** Only update combo box items or grid sources when contents actually change (`SetChoices`, `SetParticipants`, `Bind`).
- **Bump revisions only on real changes.** Downstream views key rebuilds on revision numbers.
- **Use `control.SetVisible(x)` (`Ui.cs`) for repeated visibility writes.** Reading `control.Visible` returns false under a hidden parent and triggers redundant writes every tick.
- **Keep interactive controls stationary.** Give variable-width text before a button or dropdown a fixed-width cell; moving a combo box closes its popup.
- **Avoid unconditional `PerformLayout()` or `Invalidate()` on timer ticks.**
- **Read committed choices, not hover highlights.** Use `WardComboBox` everywhere and read `ChosenIndex` / `ChosenItem` / `ChosenChanged` instead of stock `SelectedIndex`.
- **Update grids in place.** Bind once to a `BindingList` and update with `grid.SyncRows(list, rows, key)`.
- **Do not auto-size dynamic labels** sharing a row with interactive inputs.

Run new regression checks against unfixed code first to confirm they fail. Add a scenario to the `stability` suite in `tools/run_ui_checks.py` for any new page or timer.

## One lobby, one identity

- One lobby stay runs from opening the lobby screen until leaving or game end (`MenuSnapshot.LobbyStay`). `LobbyVisits`, `PlayerRoster.Lobby`, and listing joins all key on it.
- **Never key a lobby on fields Warcraft sends asynchronously** (map path, players, host, advertised hash)—a lobby must preserve its identity when Warcraft saves `map~1.w3x`.
- Between the initial `GameLobbySetup` (host filename, no players) and the settled message (actual local path), `LobbyPending` is true; pending lobbies receive no verdict, file check, or list entry (`MenuSnapshot.SettleLimit` bounds the wait).
- Test lobby logic by replaying real message sequences through `MenuObserver` (`lobby-visit` suite), not hand-built snapshots.

## Match results

- Never gate Legion TD features on `LegionReplayMaps.Find(sha1)` alone; use `LegionReplayMaps.IsLegion(match)` for recorded matches.
- Do not require a map to be pinned ahead of time for basic result reporting—provide clearly labeled fallbacks when map-specific parsing is unavailable.
- Stored matches refresh when a new read recognizes more (`MatchHistoryStore.ReadsMore`). Only bump `ReplayMatchImporter.EvidenceVersion` when the persisted schema changes (older builds reject unknown versions).
- Map standing (`MatchLedger.Standing`) comes strictly from the map file’s identity—never infer map identity or cheating from replay contents. `MainForm.SyncMatchMapFacts` feeds `MapFacts` into the ledger without coupling match history to SQLite.
- **Local skill is experimental and off by default** (`PresentationSettings.LocalSkill`). Respect `SetLocalSkill` everywhere it appears. Use "counted" / "not counted" for match standing; reserve "rating" on screen for the user’s 1–5 personal rating.

## Evidence wording and game text

Keep these distinctions true in all UI copy:

- An **advertised** hash is never "verified"—only locally hashed bytes are.
- **No known cheat found** never means "clean".
- A publisher release match establishes provenance, not a safety guarantee.
- Local skill is LobbyWatch’s own estimate and stays separate from game-reported ELO.
- Keep raw Warcraft color codes (`|cAARRGGBB…|r`) in stored identifiers for matching, and strip for display only through `GameText.Plain` or `CompactMapStatus.SafeText`.
- Size controls with `AutoSize`, fill weights, and sensible minimum widths so long names and labels fit cleanly.

## C# readability and formatting

Keep independent decisions separate. Use early returns for ineligible cases and name the domain rule when a condition needs several lines. For example, scoreboard polling checks the game session, outstanding rows and map support separately. Keep a short comparison inline when its meaning is clear.

Run `dotnet tool restore` from the repository root to install the pinned CSharpier version. CI runs the same check on Windows. The settings in `.editorconfig` specify a 120-column target and LF line endings.

- To format the app, libraries and tests, run `dotnet csharpier format monitor library`. You can also give it individual file paths.
- To check formatting without editing files, run `dotnet csharpier check monitor library`.

## Documentation corrections

AI tools helped draft much of the documentation, with some human review. If a step doesn’t match the app, [open an issue](https://github.com/g3v0/LobbyWatch/issues) with a link to the page, your LobbyWatch version and what you saw. You can also send a pull request with the corrected wording.

## Commits, files, and reporting

- Commit in small, focused steps; keep mechanical reformatting separate from behavior changes.
- `.gitattributes` stores files byte-for-byte (`* -text`) because packaging and fixtures hash file bytes. Do not add line-ending normalization. Use LF for text files and follow `.editorconfig` for C#.
- Never commit map files, replays, packet captures, traces, real BattleTags, user-profile paths, or saved state. Fixtures under `monitor/Tests/Fixtures` must be synthetic or explicitly publishable with fictional names.
- Never attach a cheat map or download link to an issue or PR—use the **Map report** issue form with filename and hashes only. Report security issues privately per [SECURITY.md](SECURITY.md).

## Licence

LobbyWatch is released under the [MIT licence](LICENSE). Contributions are accepted under the same licence. Adapted third-party code requires a compatible licence and an entry in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
