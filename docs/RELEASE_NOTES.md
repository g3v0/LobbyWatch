# LobbyWatch 1.13.5 for Windows

Under **Assets**, download **`LobbyWatch-v1.13.5-win-x64.zip`** and its matching `.sha256` file. The ZIP includes the app, .NET and the user guide. The source archives require a build.

## Highlights

LobbyWatch helps you check Warcraft III custom maps and keep track of the people you play with.

- Highlight a lobby to see the map the host advertises. Open **Details** to compare it with local files and publisher records.
- Choose **Check folder → Start check** to find known cheats, duplicates and modified copies. Review grouped results and confirm each cleanup step. Tower Survivors 2x variants no longer appear as newer releases.
- Save player notes and ratings, hover over a host icon to read your note, and press **Ctrl+Shift+G** in Warcraft to open the player HUD.
- Look up teams and results in **Matches**. Replay controls are below the list. Replay autosave is optional. Supported Legion TD scoreboards can add results and ELO.

Map definitions update automatically while monitoring. You choose when to install app updates.

## Install

1. On Windows 10 or 11 x64, download the Windows ZIP and its matching `.zip.sha256` checksum.
2. Open PowerShell in the download folder. Run `Get-FileHash .\LobbyWatch-v1.13.5-win-x64.zip -Algorithm SHA256` and compare the hash with the first value in the checksum file. Discard the ZIP if the values differ.
3. Choose **Extract All** in File Explorer. Use a writable local folder and keep `runtime` beside `LobbyWatch.exe`.
4. Open `LobbyWatch.exe` and confirm your Warcraft map folder. Windows SmartScreen may show a warning because the executable is unsigned.

## Upgrade

In **Settings → Updates**, review the release notes. Close Warcraft III before approving installation. Once the download finishes, choose **Exit** from the tray menu. Keep using your original shortcut. **Roll back…** is available after an in-app upgrade.

For a manual upgrade, exit LobbyWatch and extract the new ZIP into a fresh folder. Back up `%LOCALAPPDATA%\LobbyWatch` with the app closed if you may switch back. Earlier versions may be unable to read newer history.

## Compatibility

Live game readers support Warcraft III **3.0.1.24371**. Local file checks and replay imports work independently of the installed game build.

The ZIP includes `docs/USER_GUIDE.md` and `docs/WHAT_LOBBYWATCH_READS.md` for setup, troubleshooting and privacy details.
