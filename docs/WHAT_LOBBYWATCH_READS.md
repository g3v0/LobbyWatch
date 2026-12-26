# What LobbyWatch reads

You can check a folder with Warcraft closed. Live monitoring is optional. To start paused, turn off **Monitor Warcraft III** in setup. In Advanced mode, **Settings → Monitoring** lets you choose individual checks.

LobbyWatch never writes to game memory, injects code or sends game input. It listens to the local menu connection and reads selected fields from Warcraft and its menu browser on the supported game build. Unsupported builds leave those details unavailable.

## While you play

| When | What LobbyWatch uses |
| --- | --- |
| Waiting for Warcraft | The game process, executable, local listener and session identifier. You can require confirmation before connecting. |
| Browsing Custom Games | Listings, hosts, map paths, advertised hashes and the highlighted row. For overlays, the menu reader checks visible labels, row positions, scroll offsets and the selected host. |
| Choosing a file in Create Game | Selected filename and folder. Row icons also use the visible files and their positions. LobbyWatch checks the matching files under your Maps folder. |
| Joining a lobby | Room hash, map path, roster, slots, player colors and BattleTags. Download events and open map-file handles help identify the local copy. Joined-lobby annotations use visible player fields and pointer position to place notes and ratings. |
| Playing and finishing | Game-state events, teams and available result screens. During supported Legion TD matches the final scoreboard can supply outcomes, departures and ELO. After a game the app may look for a matching recent replay. |

Menu overlays can keep tracking visible rows while you work in another window. LobbyWatch checks window positions and visibility without reading the other windows’ contents. Covering or minimizing Warcraft pauses those overlay checks. Game countdown and play suspend browsing checks. File-only monitoring cannot infer the game phase from menu events.

## Files on your PC

- **Maps.** LobbyWatch reads names, metadata, SHA-1 and SHA-256 hashes. A restricted helper reads embedded text and artwork. Folder checks keep names and hashes local. Guided cleanup asks before changing files.
- **History.** Settings, map records, notes, ratings, lobby visits and matches live in `%LOCALAPPDATA%\LobbyWatch`. The [user guide](USER_GUIDE.md#where-your-data-lives) explains backups. Review diagnostic exports before sharing them.
- **[Overlay timings](USER_GUIDE.md#overlay-timings).** LobbyWatch records local timestamps, event types, durations and counts while handling focus changes, list updates and lobby updates. These measurements use existing observations. They contain no window titles, process IDs, app names, player names, map names or messages and stay on this PC.
- **Hive downloads.** The built-in Hive Workshop browser saves downloads in `%LOCALAPPDATA%\LobbyWatch\HiveDownloads`. It keeps a separate WebView2 profile in `%LOCALAPPDATA%\LobbyWatch\HiveBrowser`.
- **Replays.** Ordinary imports run locally. Folder polling has its own switch under **Matches → Replay options**. Scanning older replays is manual.

## Internet access

| Feature | What leaves your PC |
| --- | --- |
| Map catalogs | Requests for enabled publisher lists, signed definitions and community subscriptions. Hosts see your IP address. The default signed feed uses `raw.githubusercontent.com` and can retry once through `api.github.com` after a temporary HTTP error. Signed definitions refresh while monitoring and stay available offline. |
| Publisher pages and downloads | Requests to the selected sites for their pages or files. The Hive browser uses a separate local cookie profile. A web page may load third-party content. |
| App updates | Requests to GitHub for a signed release list, daily by default. GitHub checks for the app, publishers and map catalogs start at least 100 ms apart and can retry once after HTTP 503. An approved update also requests the Windows ZIP. Before installing or rolling back, LobbyWatch checks for Warcraft processes. |
| Optional **Legion stats…** recovery | After confirmation, `mapward-decoder.gevogk.workers.dev` receives username information, sync codes and game counts. These can identify players. The service sees your IP address. Replay files, chat and notes stay local. To disable online recovery, remove `decoder-host.txt` beside `LobbyWatch.exe` and restart the app. Local replay import still works. |

**Pause monitoring** stops live observation and automatic map verification. App checks and configured replay imports have separate schedules. Choose **Manual** in **Settings → Updates** to turn off scheduled app checks.

[Network destinations and security policy](../SECURITY.md) · [Manual recovery](USER_GUIDE.md#older-replay-recovery) · [Update controls](USER_GUIDE.md#app-and-definition-updates)
