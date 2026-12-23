# LobbyWatch

LobbyWatch is a Windows app for **Warcraft III custom games**. It helps you check which map a lobby is hosting, spot modified copies on your PC and remember who you’ve played with.

[Windows downloads](https://github.com/g3v0/LobbyWatch/releases) · [Supported maps](docs/SUPPORTED_MAPS.md) · [User guide](docs/USER_GUIDE.md) · [Privacy and game access](docs/WHAT_LOBBYWATCH_READS.md)

## Features

- **Check a lobby before joining.** Highlight a game in Custom Games to see what the host advertises. Open Details to compare it with the files on your PC.
- **Check a map before hosting.** Select a map in Create Game to verify that exact local copy.
- **Review downloaded maps.** Find known cheats, publisher mismatches, duplicates and missing releases. Choose which files to keep, quarantine, rename or replace.
- **Recognize players.** Save private notes, ratings and Avoid flags. Use **Ctrl+Shift+G** to see your player HUD while Warcraft has focus.
- **Review matches.** Look up past teams and results even without replay autosave. Supported Legion TD scoreboards can add player results and ELO. Import saved replays for additional evidence.

## Getting started

1. On Windows 10 or 11 x64, open [Releases](https://github.com/g3v0/LobbyWatch/releases) and choose the file ending in `-win-x64.zip` under **Assets**. The source archives are for developers.
2. Choose **Extract All** and open `LobbyWatch.exe`. Keep the adjacent `runtime` folder in place. The ZIP includes .NET. [Installation and checksums](docs/RELEASE_NOTES.md#install)
3. Confirm your map folder in setup. Choose **Check folder…** to try it with Warcraft closed, or open **Custom Games** and highlight a lobby.

Live game readers currently support Warcraft III **3.0.1.24371**. You can check local maps and import replays on other builds.

## What a map check tells you

**Advertised** means the host reported a particular map hash. **Verified** means LobbyWatch found matching file contents on your PC. Two files with the same name can have different verdicts. A publisher match identifies a release but cannot guarantee safety. [Understanding verdicts](docs/USER_GUIDE.md#verdicts-warnings-and-map-evidence)

LobbyWatch reads selected game data without changing game memory or sending input. Your notes and history stay local. Signed map definitions refresh automatically while monitoring. You decide when to download and install app updates. [Data and network use](docs/WHAT_LOBBYWATCH_READS.md)

## Development and support

[Build from source](CONTRIBUTING.md#build-and-test) · [Architecture](docs/ARCHITECTURE.md) · [Report a security issue or suspicious map](SECURITY.md) · [MIT licence](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

LobbyWatch is independent of Blizzard Entertainment. Warcraft III is a trademark of Blizzard Entertainment.
