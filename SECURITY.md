# Security policy

## Reporting a vulnerability

Use the repository’s **Security → Report a vulnerability** advisory form when available. If private reporting is unavailable, ask a maintainer for a private contact without posting vulnerability details publicly.

Do not open a public issue, discussion, or pull request for a security vulnerability.

Include the LobbyWatch version, Windows version and Warcraft III build, along with steps to reproduce the issue and its impact. If a maintainer needs a map or replay, arrange a private transfer first.

This volunteer project has no bug bounty. Fixes target the latest release.

## Report a suspicious map or incorrect verdict

Use the **Map report** issue form. Include the filename, SHA-1, SHA-256 and where you encountered the map. Leave out the file itself and any download links. Remove player names, sync codes and personal paths from evidence before posting.

LobbyWatch shows both hashes for checked files. To calculate them in PowerShell, replace the example path and copy only the hash values.

```powershell
$map = 'C:\Maps\Example.w3x'
Get-FileHash -Algorithm SHA1 -LiteralPath $map
Get-FileHash -Algorithm SHA256 -LiteralPath $map
```

## What LobbyWatch does on your computer

Understanding LobbyWatch’s intended boundaries helps determine whether an issue is a security vulnerability:

- **Read-only game observation:** Opens Warcraft III and its embedded browser processes with query and read access only, reads bounded memory regions on the supported build (`3.0.1.24371`), and lists open file handles via `LobbyWatch.HandleProbe.exe`. Never writes to game memory, injects code, or sends keyboard/mouse input.
- **Receive-only local socket:** Listens to Warcraft III’s loopback menu WebSocket without sending application messages.
- **Local files:** Profile state stays in `%LOCALAPPDATA%\LobbyWatch`. An approved app download uses a temporary ZIP that closes on exit. The updater installs into `LobbyWatch.updates` under the original portable folder without requesting elevation.
- **App updates.** With checks enabled, startup and daily requests go to `raw.githubusercontent.com/g3v0/LobbyWatch/main/updates/windows-x64.json`. A failed request retries in an hour. Approved ZIP downloads use `github.com/g3v0/LobbyWatch` and may redirect over HTTPS to `release-assets.githubusercontent.com` or `objects.githubusercontent.com`. A pinned root signature binds the app release, notes, size, archive and package file list. The verifier requires a distinct app message prefix. Map publisher grants cannot authorize apps. Each forwarded launch rechecks the signature and file hashes. Release executables remain unsigned by Authenticode.
- **In-game scoreboard read:** During recognized Legion TD matches on the supported build, reads the displayed final scoreboard to record player results and ELO locally.
- **Map verification.** LobbyWatch reads map metadata and file hashes locally. It compares them with publisher and catalog records. A matching hash identifies a file and cannot establish that its scripts are safe.
- **Guided cleanup.** One confirmation covers the selected batch. Direct transfers use the enabled GitHub publishers or signed YouTD assets over HTTPS. GitHub redirects are limited to `release-assets.githubusercontent.com` and `objects.githubusercontent.com`. LobbyWatch checks the release before and after transfer and requires the publisher SHA-256 before moving a temporary file into place. Existing files stay intact. A page without a direct file opens in the user's browser for manual download.
- **Untrusted maps.** `LobbyWatch.MapReader.exe` reads embedded titles, descriptions, minimaps and loading screens in a restricted Windows process with no network capabilities. It receives a read-only handle for each request. The app checks the returned text and raw pixel sizes. A crash or timeout ends the reader. Hashing remains independent. Select **Settings → Maps → Local map images → Never** to require a click for every image.
- **Network use.** LobbyWatch has no telemetry. These features can make network requests.
  1. GitHub Releases API — about every 30 minutes while monitoring, for the enabled Legion TD and DBZ Tribute Reforged release lists. The client pins the two repositories and keeps separate caches. An announcement alone cannot verify a file.
  2. The [signed definitions feed on GitHub](https://raw.githubusercontent.com/g3v0/lobbywatch-definitions/main/definitions/bundled.json) is enabled by default. LobbyWatch checks about every 30 minutes while monitoring and verifies each update with the embedded public key. Users can disable it or choose an HTTPS mirror.
  3. **Check on Hive** requests the Tower Survivors release page. The in-app Hive browser uses a separate WebView2 profile in `%LOCALAPPDATA%\LobbyWatch\HiveBrowser`. Pages can load third-party content. Interactive pages are limited to Hive over HTTPS. A Hive download can redirect to a separate HTTPS file host. LobbyWatch disables scripts on delivery hops and stops a non-Hive document if it loads. The download prompt shows the source before saving. A page script scrolls to and outlines a single matching bundle link on the supported Direct Strike and Tower Survivors threads. It does not click the link or read cookies. LobbyWatch does not export browser cookies or grant web pages access to catalog methods. Downloads require approval and a separate confirmation before copying into Warcraft III. An approved transfer from a supported thread through its matching bundle to the Hive upload host can add local trust in My catalog. The record contains the stable page URL and file identity. It cannot change the signed definitions. A publisher match identifies bytes and cannot guarantee safe content.
  4. Manual and opt-in six-hour Direct Strike checks request patch notes from `www.ds-report.com`. An announced version alone cannot verify a file.
  5. Enabled community catalog subscriptions contact their configured hosts every six hours while monitoring and on manual refresh. Folder checks keep local filenames and hashes on this PC.
  6. Online Legion recovery sends username information, sync codes and game counts to `mapward-decoder.gevogk.workers.dev` only after confirmation. These can identify players. The client checks the TLS certificate for the host in `decoder-host.txt`, refuses redirects and validates returned counters before saving them.

LobbyWatch is not affiliated with or endorsed by Blizzard Entertainment.

## In scope

- A crafted map, replay, saved state file, game message or catalog response that triggers code execution or unauthorized changes to files.
- Any path by which LobbyWatch writes to the game process, injects into it, or sends game input or commands.
- Unrequested network access, disclosure beyond the documented decoder fields, decoder sandbox escapes, or a decoder response that changes unrelated match history.
- `LobbyWatch.MapReader.exe`, `LobbyWatch.HandleProbe.exe` or `LobbyWatch.Cli.exe` performing actions beyond their bounded request (especially when the handle helper runs elevated).
- Private data (player notes, BattleTags, raw game messages) written outside user-requested locations.
- Release packages whose files do not match their published SHA-256 manifest or `.sha256` digest.

## Out of scope

- A cheat map that LobbyWatch fails to detect (**No signature match** never means "clean"—use the **Map report** form to report its hashes).
- A benign map flagged as a false positive (file a normal bug or map report).
- Attacks requiring an adversary who already controls your Windows user account or has Administrator privileges.
- Vulnerabilities in Warcraft III, Windows, or unmodified upstream third-party components (report upstream, though let us know if a bundled component needs an update).
- Live lobby following not operating on Warcraft III builds other than the supported one.
