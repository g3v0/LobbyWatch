# LobbyWatch

LobbyWatch is a Windows companion for **Warcraft III custom games**. It helps you spot suspicious maps before you join, check your downloads before you host, and keep notes on the people you play with.

## Quickstart

LobbyWatch runs on **Windows 10/11 (x64)**. Live monitoring supports **Warcraft III: Reforged 3.0.1.24371**.

1. **[Download the latest LobbyWatch for Windows x64 (ZIP)](https://github.com/g3v0/LobbyWatch/releases/download/v1.13.18/LobbyWatch-v1.13.18-win-x64.zip)**. You can [verify the download](docs/USER_GUIDE.md#install-and-verify-the-download) before extracting it.
2. Extract the ZIP to a new folder and run **LobbyWatch.exe**. Keep the `runtime` folder beside it. The ZIP includes .NET. Windows SmartScreen may show a warning because the executable is unsigned.
3. Follow the [three setup screens](docs/USER_GUIDE.md#first-launch) for first launch.
   - Step 1, keep monitoring enabled (for overlay icons).
   - Step 2, confirm your map download folder, usually `Documents\Warcraft III\Maps\Download`.
   - Step 3, choose your preferences.
4. Open **Custom Games** in Warcraft III to see lobby verdicts right beside the game list.

![Warcraft III Custom Games showing six Legion TD lobbies. LobbyWatch marks the second with a green check and the other five with warnings.](docs/images/custom-games.png)

*Yes, it really does get this bad sometimes.*

Rows 1, 2 and 4 all say **Legion TD 11.5-beta5**, but only row 2 matches a trusted release. The **filled** red warning in row 1 means LobbyWatch found a file on this PC matching the lobby’s advertised hash. The **outlined** red warning in row 4 means it found no local match.

| Map icons | Color | Meaning |
| :---: | --- | --- |
| ![Check](docs/images/map-trusted-disk.svg) ![Clock](docs/images/map-older-disk.svg) | **Green** | Trusted release · Older trusted release |
| ![Warning](docs/images/map-fake-disk.svg) ![Cross](docs/images/map-cheat-disk.svg) | **Red** | Fake map · Known cheat |
| ![Review](docs/images/map-review-disk.svg) ![Conflict](docs/images/map-conflict.svg) | **Orange** | Needs review · Conflicting evidence |
| ![Globe](docs/images/map-variant-disk.svg) | **Blue** | Reviewed unofficial variant |
| ![Clock](docs/images/map-unverified-disk.svg) ![Up arrow](docs/images/map-newer-disk.svg) ![Question mark](docs/images/map-unknown-advertised.svg) | **Gray** | Unverified version · Newer, unconfirmed · Pending or unknown |

See the [full icon legend](#custom-games-list-icons) for examples and explanations of each verdict.

## Notes

- This tool doesn't provide extra functionality to hosts like auto-balancing, etc. You can use tools like [LegionLadder](https://legionladder.com) for that. There shouldn't be any issues running this with any other WC3 utility.
- [Open an issue](https://github.com/g3v0/LobbyWatch/issues) to report a problem, suggest a feature or request support for another map series.

---

[Releases](https://github.com/g3v0/LobbyWatch/releases) · [Supported maps](docs/SUPPORTED_MAPS.md) · [User guide](docs/USER_GUIDE.md) · [What LobbyWatch reads](docs/WHAT_LOBBYWATCH_READS.md)

---

## Try it

- **With Warcraft closed**, open **Check folder → Start check** to review suspicious files, duplicate copies, and missing official releases. Checking alone leaves your files in place. You approve any quarantine, rename, or download.
- **With Warcraft open**, highlight a lobby in **Custom Games**, or select a map in **Create Game** to verify that exact local file before hosting.

If overlays don’t appear in exclusive fullscreen, try windowed or borderless mode. Folder checks and replay imports work independently of the Warcraft III build.

## Custom Games List Icons

| Filled (on disk) | Outlined (no local match) | Verdict | What it means |
| :---: | :---: | --- | --- |
| ![Verified release on disk](docs/images/map-trusted-disk.svg) | ![Trusted release, advertised only](docs/images/map-trusted-advertised.svg) | **Trusted release** | The hash matches an official or otherwise trusted map. |
| ![Older release on disk](docs/images/map-older-disk.svg) | ![Older release, advertised only](docs/images/map-older-advertised.svg) | **Older release** | The hash matches a trusted release. A newer version is available. |
| ![Fake map on disk](docs/images/map-fake-disk.svg) | ![Fake map, advertised only](docs/images/map-fake-advertised.svg) | **Fake map** | The hash or version conflicts with the map’s claim to be an official release. |
| ![Known cheat on disk](docs/images/map-cheat-disk.svg) | ![Known cheat, advertised only](docs/images/map-cheat-advertised.svg) | **Known cheat** | The hash matches a file identified as a cheat map. |
| ![Needs review on disk](docs/images/map-review-disk.svg) | ![Needs review, advertised only](docs/images/map-review-advertised.svg) | **Needs review** | The evidence is inconclusive. Open **Details** before joining. |
| — | ![Conflicting listing evidence](docs/images/map-conflict.svg) | **Conflict** | LobbyWatch can’t tell which map hash belongs to this lobby. |
| ![Unofficial variant on disk](docs/images/map-variant-disk.svg) | ![Unofficial variant, advertised only](docs/images/map-variant-advertised.svg) | **Unofficial variant** | The hash matches a reviewed modification of the original map. |
| ![Unverified version on disk](docs/images/map-unverified-disk.svg) | ![Unverified version, advertised only](docs/images/map-unverified-advertised.svg) | **Unverified version** | An older or announced version has no publisher hash to check against. |
| ![Newer, unconfirmed on disk](docs/images/map-newer-disk.svg) | ![Newer, unconfirmed, advertised only](docs/images/map-newer-advertised.svg) | **Newer, unconfirmed** | The claimed version is newer than the latest one on record. |
| ![Unknown map on disk](docs/images/map-unknown-disk.svg) | ![Pending or unknown listing](docs/images/map-unknown-advertised.svg) | **Pending or unknown** | LobbyWatch is waiting for the hash or doesn’t recognize the map. |

Two files can have the same name and different contents. A **Fake map** warning alone doesn’t prove someone added cheats. Open **Details** to [see the evidence](docs/USER_GUIDE.md#advertised-vs-verified).

## Have I played with them before?

![A joined Legion TD lobby with player names hidden, blue win and loss records, and plus buttons for private notes.](docs/images/joined-lobby.png)

Turn on **Advanced** and set your BattleTag under **Matches → Replay options**, then hover over a record to see how often **you** won with that player and against them.

Click **+** to leave a private note. Next time you see that player, hover over the note icon to remember why you wanted them on your team. Or why you didn’t.

Already in a game? Press **Ctrl+Shift+G** to open the player HUD, edit a note, rate a player or mark someone **Avoid**.

![LobbyWatch player HUD with sample players, records, star ratings, Avoid flags and notes.](docs/images/player-colors.png)

## Inside LobbyWatch

In **Simple** mode, **Current** shows the map and roster. **History** lets you revisit a lobby even if you never played the match.

In **Advanced** mode, **Map monitor** brings the current lobby and history together. Look up a BattleTag in **Players**, review teams and results in **Matches**, or compare files in **Local maps**. Both modes include **Check folder**.

## Supported maps

On supported **Legion TD** versions, LobbyWatch can read the final scoreboard to save player results, awards and ELO changes even with replay autosave off.

**Tower Survivors**, **Battle Tanks**, **DBZ Tribute**, **Direct Strike** and other maps have their own release checks. [See supported maps, editions and publisher links](docs/SUPPORTED_MAPS.md). You can keep notes and compare files for any custom map.

## Privacy and updates

Notes, ratings and history stay on your PC. You approve changes to downloaded maps.

LobbyWatch sends no usage telemetry. You can configure periodic update checks in Settings. If you choose online Legion stats recovery, LobbyWatch asks before sending player names, sync codes, and game counts to the recovery service.

Signed map definitions refresh automatically while monitoring. You decide when to install app updates.

[Installation and checksums](docs/USER_GUIDE.md#install-and-verify-the-download) · [Report a suspicious map or security issue](SECURITY.md) · [Build from source](CONTRIBUTING.md#build-and-test) · [Architecture](docs/ARCHITECTURE.md) · [MIT license](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

LobbyWatch is independent of Blizzard Entertainment. Warcraft III is a trademark of Blizzard Entertainment.
