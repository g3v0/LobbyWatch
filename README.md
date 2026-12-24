# LobbyWatch

LobbyWatch is a Windows companion for **Warcraft III custom games**. Spot suspicious maps before you join, check your downloads before you host, and keep private notes on the people you play with.

[Download for Windows](https://github.com/g3v0/LobbyWatch/releases) · [Supported maps](docs/SUPPORTED_MAPS.md) · [User guide](docs/USER_GUIDE.md) · [What LobbyWatch reads](docs/WHAT_LOBBYWATCH_READS.md)

## Which lobby would you join?

It feels like there's been an epidemic of hacked maps recently.

![Warcraft III Custom Games showing six Legion TD lobbies. LobbyWatch marks the second with a green check and the other five with warnings.](docs/images/custom-games.png)

*Yes, it really does get this bad sometimes.*

Two files can have the same name and different contents. A green **check** means the map matches a trusted release. A red **warning** means the map failed a release check. A **cross** marks a known cheat.

A mismatch alone doesn’t prove someone added cheats. If a map claims to be an official release but the files differ, LobbyWatch treats it as untrusted by default.

An outlined icon uses the map hash the host **advertised**. A filled icon means LobbyWatch also checked a matching file on your PC. Open **Details** to [see the evidence](docs/USER_GUIDE.md#advertised-vs-verified).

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
