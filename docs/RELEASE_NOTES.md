# LobbyWatch 1.13.8 for Windows

Download **`LobbyWatch-v1.13.8-win-x64.zip`** and its matching `.sha256` file. The ZIP includes the app, .NET and the user guide. The source archives require a build.

## What’s new since 1.13.5

- **Custom Games** icons and the host tooltip disappear as soon as LobbyWatch detects that you joined a lobby or backed out of the list. Icons stay steady through a single missed refresh.
- **Check folder** supports **Alt+Left** and **Alt+Right** to move between results without losing your checkmarks. In Simple mode, **Current** shows a single action to resume monitoring when paused.
- **Settings → Labels and alerts** previews the four map badges as you edit their labels and colors. If you edit another setting during a save, the dialog stays open and marks the remaining changes.
- The **Players HUD** highlights shortcuts and adds a clear button to the **All players** search box. LobbyWatch also does less work when the roster stays the same.
- **Local maps** makes long details easier to scroll. **Map catalogs** keeps actions below the selected map’s details. Hive downloads show activity even when the file size is unknown.
- The **user guide** now includes illustrated setup and cleanup steps, a keyboard shortcut table and help reading Warcraft exit diagnostics.

Map definitions update automatically while monitoring. You choose when to install app updates.

## Install

1. On Windows 10 or 11 x64, download the Windows ZIP and its matching `.zip.sha256` checksum.
2. Open PowerShell in the download folder. Run `Get-FileHash .\LobbyWatch-v1.13.8-win-x64.zip -Algorithm SHA256` and compare the hash with the first value in the checksum file. Discard the ZIP if the values differ.
3. Choose **Extract All** in File Explorer. Use a writable local folder and keep `runtime` beside `LobbyWatch.exe`.
4. Open `LobbyWatch.exe` and confirm your Warcraft map folder. Windows SmartScreen may show a warning because the executable is unsigned.

## Upgrade

In **Settings → Updates**, review the release notes. Close Warcraft III before approving installation. Once the download finishes, choose **Exit** from the tray menu. Keep using your original shortcut. **Roll back…** is available after an in-app upgrade.

For a manual upgrade, exit LobbyWatch and extract the new ZIP into a fresh folder. Back up `%LOCALAPPDATA%\LobbyWatch` with the app closed if you may switch back. Earlier versions may be unable to read newer history.

## Compatibility

Live game readers support Warcraft III **3.0.1.24371**. Local file checks and replay imports work independently of the installed game build.

The ZIP includes `docs/USER_GUIDE.md` and `docs/WHAT_LOBBYWATCH_READS.md` for setup, troubleshooting and privacy details.
