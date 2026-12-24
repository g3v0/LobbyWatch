# LobbyWatch

LobbyWatch is a Windows companion for **Warcraft III custom games**. Spot suspicious maps before you join, check your downloads before you host, and keep private notes on the people you play with.

[Download for Windows](https://github.com/g3v0/LobbyWatch/releases) · [Supported maps](docs/SUPPORTED_MAPS.md) · [User guide](docs/USER_GUIDE.md) · [What LobbyWatch reads](docs/WHAT_LOBBYWATCH_READS.md)

## Which lobby would you join?

It feels like there's been an epidemic of hacked maps recently.

![Warcraft III Custom Games showing six Legion TD lobbies. LobbyWatch marks the second with a green check and the other five with warnings.](docs/images/custom-games.png)

*Yes, it really does get this bad sometimes.*

The second lobby’s green check marks a **verified release**. Compare the red warnings in rows 1 and 4. In row 1, the **filled** icon means LobbyWatch checked a matching file on disk. In row 4, the **outlined** icon means it only has the hash the host advertised.

| On disk | No local match | Verdict | What it means |
| :---: | :---: | --- | --- |
| ![Verified release on disk](docs/images/map-trusted-disk.svg) | ![Trusted release, advertised only](docs/images/map-trusted-advertised.svg) | **Trusted release** | The hash matches an official or otherwise trusted map. |
| ![Fake map on disk](docs/images/map-fake-disk.svg) | ![Fake map, advertised only](docs/images/map-fake-advertised.svg) | **Fake map** | The hash or version conflicts with the map’s claim to be an official release. |
| ![Known cheat on disk](docs/images/map-cheat-disk.svg) | ![Known cheat, advertised only](docs/images/map-cheat-advertised.svg) | **Known cheat** | The hash matches a file identified as a cheat map. |
| ![Older release on disk](docs/images/map-older-disk.svg) | ![Older release, advertised only](docs/images/map-older-advertised.svg) | **Older release** | The hash matches a trusted release. A newer version is available. |
| ![Needs review on disk](docs/images/map-review-disk.svg) | ![Needs review, advertised only](docs/images/map-review-advertised.svg) | **Needs review** | The evidence is inconclusive. Open **Details** before joining. |
| — | ![Conflicting listing evidence](docs/images/map-conflict.svg) | **Conflict** | LobbyWatch can’t tell which map hash belongs to this lobby. |
| ![Unofficial variant on disk](docs/images/map-variant-disk.svg) | ![Unofficial variant, advertised only](docs/images/map-variant-advertised.svg) | **Unofficial variant** | The hash matches a reviewed modification of the original map. |
| ![Unverified version on disk](docs/images/map-unverified-disk.svg) | ![Unverified version, advertised only](docs/images/map-unverified-advertised.svg) | **Unverified version** | An older or announced version has no publisher hash to check against. |
| ![Newer, unconfirmed on disk](docs/images/map-newer-disk.svg) | ![Newer, unconfirmed, advertised only](docs/images/map-newer-advertised.svg) | **Newer, unconfirmed** | The claimed version is newer than the latest one on record. |
| ![Unknown map on disk](docs/images/map-unknown-disk.svg) | ![Pending or unknown listing](docs/images/map-unknown-advertised.svg) | **Pending or unknown** | LobbyWatch is waiting for the hash or doesn’t recognize the map. |

Two files can have the same name and different contents. A **Fake map** warning alone doesn’t prove someone added cheats. Open **Details** to [see the evidence](docs/USER_GUIDE.md#advertised-vs-verified).

## Try it

1. On Windows 10 or 11 (x64), open [Releases](https://github.com/g3v0/LobbyWatch/releases) and download the file ending in `-win-x64.zip` under **Assets**.
2. Choose **Extract All** and run `LobbyWatch.exe`. Keep the `runtime` folder beside it. The ZIP includes .NET.
3. Confirm your Warcraft map folder in setup. The usual location is `Documents\Warcraft III\Maps\Download`.

**With Warcraft closed**, open **Check folder → Start check**. Review suspicious files, duplicate copies and missing official releases. You choose what to quarantine, rename or download. Running the check alone leaves your files in place.

**With Warcraft open**, highlight a lobby in **Custom Games**. Hosting instead? Select a file in **Create Game** to check that exact copy.

Live monitoring supports **Warcraft III: Reforged 3.0.1.24371**. Use windowed or borderless mode for overlays. Exclusive fullscreen can hide them. Folder checks and replay imports work independently of the game build.

## Have I played with them before?

![A joined Legion TD lobby with player names hidden, blue win and loss records, and plus buttons for private notes.](docs/images/joined-lobby.png)

Set your BattleTag under **Matches → Replay options**, then hover over a record to see how often **you** won with that player and against them.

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

Live monitoring is optional. LobbyWatch reads selected game data without writing to game memory or sending input. Notes, ratings and history stay on your PC. [What LobbyWatch reads and when it connects](docs/WHAT_LOBBYWATCH_READS.md)

LobbyWatch sends no usage telemetry. You can configure periodic update checks in Settings. If you choose online Legion stats recovery, LobbyWatch asks before sending player names, sync codes and game counts to the recovery service.

Signed map definitions refresh automatically while monitoring. You decide when to install app updates.

[Installation and checksums](docs/RELEASE_NOTES.md#install) · [Report a suspicious map or security issue](SECURITY.md) · [Build from source](CONTRIBUTING.md#build-and-test) · [Architecture](docs/ARCHITECTURE.md) · [MIT licence](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

LobbyWatch is independent of Blizzard Entertainment. Warcraft III is a trademark of Blizzard Entertainment.
