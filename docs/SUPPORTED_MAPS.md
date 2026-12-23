# Supported maps

You can use LobbyWatch with **any Warcraft III custom map** to compare file hashes, find duplicate copies and keep private player notes. If a friend hosts a map you’ve never seen, you can still check whether your copy matches the file advertised in the lobby.

To tell you **who released a file**, LobbyWatch needs a matching publisher record. The table shows the coverage included with LobbyWatch 1.13.0. Signed definitions can add releases and warnings between app updates. For the current list, open **Advanced → Map catalogs**, choose a series and search by version, filename or hash.

## Maps with publisher records

| Map series | Release source | What to look for |
| --- | --- | --- |
| Battle Tanks | Discord | Standard, Protected and Beta files have separate records. The website can lag behind Discord. |
| DBZ Tribute Elite | Discord | Standard and Rando editions are tracked separately. |
| DBZ Tribute Hollow | Discord | Hollow shares a community with Elite and Reforged. Each branch has its own verified files. |
| DBZ Tribute Reforged | [GitHub releases](https://github.com/dbz-tribute-reforged/dbz-tribute-reforged/releases) | LobbyWatch can check GitHub directly. The signed catalog also covers older files that had no published hash. |
| Direct Strike | [Hive Workshop](https://www.hiveworkshop.com/threads/direct-strike.328159/) | **Check patch** looks up the latest version. A new version can appear before its file hash is available. |
| Legion TD | [Team OZE releases](https://github.com/team-oze/Legion-TD/releases) | Battle.net and W3Champions builds can share a version number but have different hashes. LobbyWatch can check GitHub directly. |
| Tower Survivors | Discord and [Hive Workshop](https://www.hiveworkshop.com/threads/tower-survivors.353429/) | **Check on Hive** looks up the version. The publisher sometimes skips version numbers. |
| Xnd Hero Siege | [Hive Workshop](https://www.hiveworkshop.com/threads/xnd-hero-siege-1-55.316255/) | A ZIP can contain several versions. LobbyWatch checks each playable map separately. |
| YouTD | [YouTD website](https://youtd.co/) | Compare Classic and Reforged separately, then check the tileset. |

**Tower Survivors: Endless Ascension** has reviewed warnings and an unofficial variant only. It has no verified release channel in this catalog. A Tower Survivors release cannot verify an Endless Ascension file.

Open **Map sources** for publisher links, including Discord communities. The desktop app receives reviewed hashes through signed definitions without reading Discord channels. [Catalog updates](USER_GUIDE.md#catalog-updates) explains how to refresh individual sources.

## What if my version is missing?

A missing catalog entry leaves the publisher unconfirmed. A **Fake map** warning needs evidence that a file conflicts with a release it claims to be. A **Known cheat** warning identifies a specific flagged file. Even a publisher match cannot guarantee that a map is safe.

Open **Details** to see the evidence. A lobby advertises a SHA-1 hash. Some warnings have only a SHA-256 hash, so LobbyWatch needs a local copy to check them. If you maintain your own list, **My catalog** lets you record a decision for an exact file. [How map verdicts work](USER_GUIDE.md#verdicts-warnings-and-map-evidence)

## Match results

- **Two-team games** can appear in [Matches](USER_GUIDE.md#match-history-and-post-game-review) even with replay autosave off. A clear Warcraft score screen can establish a winner. If the evidence is incomplete, you can review the game and enter a result when both teams and all players are known.
- **Legion TD** also has a final scoreboard reader for compatible versions. It can record individual results and ELO. Leaving before LobbyWatch confirms the board can leave those details missing. A replay can add evidence, but it cannot recreate a missed final scoreboard.

Live monitoring supports Warcraft III **3.0.1.24371**. You can check local maps and import saved replays with Warcraft closed.
