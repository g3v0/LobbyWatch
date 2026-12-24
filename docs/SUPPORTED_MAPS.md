# Supported maps

| Map | Release sources | Coverage |
| --- | --- | --- |
| Legion TD | [Team OZE releases](https://github.com/team-oze/Legion-TD/releases) · [Team OZE Discord](https://discord.gg/dhtvnvH) | Battle.net and W3Champions builds have separate hashes. [Scoreboard and replay features](#legion-td) |
| Tower Survivors | [Tower Survivors Discord](https://discord.gg/eUMdqAGyrb) · [Hive Workshop](https://www.hiveworkshop.com/threads/tower-survivors.353429/) | Map files from Discord and version checks on Hive. |
| Battle Tanks | [WC3 Battle Tanks Discord](https://discord.gg/FbbGbHj) → `#map-versions` · [Website](https://btanks.net/wordpress/) | Standard, Protected and Beta builds. |
| DBZ Tribute Elite | [DBZ Tribute Discord](https://discord.gg/vayXJSZ) → Elite releases | Standard and Rando editions. |
| DBZ Tribute Hollow | [DBZ Tribute Discord](https://discord.gg/vayXJSZ) → Hollow announcements | Hollow releases are verified separately from Elite and Reforged. |
| DBZ Tribute Reforged | [GitHub releases](https://github.com/dbz-tribute-reforged/dbz-tribute-reforged/releases) · [DBZ Tribute Discord](https://discord.gg/vayXJSZ) | Direct GitHub checks and reviewed hashes for older releases. |
| Direct Strike | [Hive Workshop](https://www.hiveworkshop.com/threads/direct-strike.328159/) · [Direct Strike Reforged Discord](https://discord.gg/YXRuCXS7hw) | **Check patch** looks up the latest version. File verification uses the Hive download. |
| Xnd Hero Siege | [Hive Workshop](https://www.hiveworkshop.com/threads/xnd-hero-siege-1-55.316255/) · [Xnd Hero Siege Discord](https://discord.gg/nQf4KUbmnr) | Each playable map in the ZIP is checked separately. |
| YouTD | [YouTD website](https://youtd.co/) · [YouTD Discord](https://discord.gg/KMAAvJg) | Classic and Reforged releases, tracked by tileset. |

**Tower Survivors: Endless Ascension** is a separate series. Its catalog covers known cheats and unofficial variants only.

**Direct Strike**, **Tower Survivors**, and **Xnd Hero Siege** also support the built-in **Hive Workshop** browser from Folder check and Map catalogs, letting you download and verify files without leaving LobbyWatch.

Open **Advanced → [Map catalogs](USER_GUIDE.md#map-catalogs)** to check a specific version. File comparisons, duplicate detection and player notes work with any custom map.

## Map-specific features

### Legion TD

- **Game HUD.** Press **Ctrl+Shift+G** to see the West and East rosters and each player’s last known ELO.
- **Final scoreboard.** On compatible Team OZE versions, LobbyWatch can save player stats, awards, ELO and rating changes even with replay autosave off. Review them in **Matches → Result evidence**.
- **Individual results.** LobbyWatch tracks early departures separately from the team result. In a draw, a player who left early can receive a loss while teammates who stayed keep their draw.
- **[Replay recovery](USER_GUIDE.md#older-replay-recovery).** Open **Matches → Replay options → Legion stats…** to recover starting ELO, games played, wins and early departures from saved replays. Online recovery requires confirmation each time.

Other maps may gain their own scoreboard or replay features in future releases. To report a suspicious map or request coverage for another map series, [open a map report](https://github.com/g3v0/LobbyWatch/issues/new?template=map_report.yml) or review [SECURITY.md](../SECURITY.md).
