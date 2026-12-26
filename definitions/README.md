# LobbyWatch release definitions

`releases.json` records map files reviewed by LobbyWatch. Each entry records the file’s **SHA-256**, its **SHA-1** when available for lobby matching, its classification (`trusted_release`, `known_cheat`, or `unofficial_variant`), map series (`family`), version and publisher. Private review notes stay outside the public catalog. Stable public `source` and `download_url` fields are included when available and omitted for releases distributed only in private channels.

LobbyWatch can read and hash a map without a signature. A hash identifies the bytes. The signature tells the app that the holder of the LobbyWatch signing key approved the catalog that pairs those bytes with a release or warning. Changing a filename, a hash or a verdict in the catalog invalidates that signature. A verified match still depends on the quality of the original review.

LobbyWatch embeds the signed `bundled.json` and its ECDSA public verification key (`public-key.der`) at build time. The online catalog can advance between builds. For the current revision and complete list, see [the catalog](releases.json).

A lobby advertises a SHA-1. Two reviewed Legion TD 11.5-beta2 modifications can be identified by that value before download. Three older modifications have only a SHA-256. For those files LobbyWatch needs a local copy or a previously measured pair of hashes. A filename alone cannot identify a known cheat.

## Series and sources

Schema 4 allows an empty `sha1` only for `known_cheat` entries without a download URL. Trusted releases and unofficial variants require both digests. Older clients retain their previous verified catalog. The current reader also accepts schemas 1–3.

In schemas 3 and 4, each record in `series` has a stable `series_id`. File records carry that ID and the current display name in `family`. Keep the ID when a display name changes. Each release series has exactly one `primary` source in `sources`. The `secondary` role identifies another reviewed page and `contact` identifies a community invitation. Only the primary identifies the release authority. Warning-only series have no release authority. A link never grants publishing permissions.

- `edition` distinguishes release lines such as Classic and Reforged. YouTD files also record `tileset`.
- `released_on` gives the publisher’s UTC calendar date where verified. A missing date means unknown.
- Public `name` values omit Warcraft’s numbered local copy suffixes, such as `~1` and `~2`. The original hosted filename may be unknown. For warnings, `version` records the claimed version. The legitimate Legion TD beta3 and the reviewed cheat share a filename and version. Their hashes distinguish them.

The Windows-signed root (envelope 1) covers the series and files together. A delegated update (envelope 2) contains that root, its permanent authorization for a specific publisher key and map series, and the full list of additions signed by that key. The revision increases by one per appended file. The publisher cannot change series metadata, replace earlier files or add warnings.

There is no renewal deadline or delegated file quota. Normal catalog size limits still apply. Once the app accepts a newer Windows root, it rejects the previous delegation, including after a restart. Offline clients receive revocations when they next fetch the updated catalog.

- **Automatic** means a new release can qualify when independent checks agree. Ambiguous uploads, changes to existing releases and exceptions described for each series need review.
- **Manual** means a reviewer approves new public hashes. A check in the app may still find an announcement or verify a qualifying local download.
- **Review only** covers warnings and unofficial variants without a verified release channel.

A file’s `source` takes priority. For a trusted file without a recorded page, LobbyWatch can show the primary series link. A community link can help locate a post, but cannot verify a file. Only `download_url` provides a direct file link.

## Releases covered

- **Legion TD** — 18 [Team OZE releases](https://github.com/team-oze/Legion-TD/releases) through 11.5-hf1, seven known cheats and one unofficial variant. For 11.0a-HF2, the reviewed `_TeamOZE.w3x` file is an unofficial variant and the reviewed `_OZE.w3x` file is a known cheat. LobbyWatch distinguishes them by hash.
- **Tower Survivors** — 73 trusted releases from 1.25.1 through 1.95. Publishers can skip numbers. A jump such as 1.90 to 1.95 does not establish that each intermediate version exists. The 2.0 warning identifies one reviewed cheat file.
- **Tower Survivors: Endless Ascension** — 3.2 (`known_cheat`) and 3.4 (`unofficial_variant`)
- **Battle Tanks** — 20 files from 9.15 beta 2 through 9.23c, including three betas. The [public download page](https://btanks.net/wordpress/downloads/) can trail the publisher’s release channel.
- **Direct Strike** — [6.5.13f](https://www.hiveworkshop.com/threads/direct-strike.328159/). The patch feed alone cannot identify a file.
- **[Xnd Hero Siege](https://www.hiveworkshop.com/threads/xnd-hero-siege-1-55.316255/)** — 1.53 and 1.55. Both maps come in the 1.55 ZIP. Each playable file has its own pair of hashes. Version 1.53 shows as an older release.
- **DBZ Tribute** — 37 trusted Elite files including 2.1md and seven Rando variants, 14 [Reforged files](https://github.com/dbz-tribute-reforged/dbz-tribute-reforged/releases) from 1.02 through 2.1e, and Hollow 3.9.1 (`trusted_release`)
- **[YouTD](https://youtd.co/)** — Reforged 1.2 R2 Icecrown and Ruins, the three 1.2 R1 tilesets, and Classic 1.2d Icecrown, Ruins, Ashenvale and Dungeon.

## Reading a version badge

| Badge | Evidence |
| --- | --- |
| Older release | The hash identifies a release with a newer version on file. Advertised uses the lobby SHA-1. Verified requires a locally hashed copy. |
| Older, unsupported | The name claims an older version for which the enabled release sources have no recorded hash. |
| Newer, unconfirmed | The name claims a version ahead of the recorded releases. The app lacks a recent publisher check that resolves the claim. |
| Listed, hash pending | A recent publisher check lists that version. The map bytes still need verification. |

Version comparisons use comparable releases in the same series and keep YouTD Classic and Reforged separate. A known cheat still takes priority. A conflicting hash for a specific recorded release or a higher claim contradicted by a successful publisher check within 30 minutes can trigger **Fake map**. Fetching the signed catalog does not refresh the publisher’s check time.

A publisher page may offer only the current release. A historical record identifies specific file contents even when a download has moved.

## Browse by map series

In **Map catalogs**, select a series to show its newest versions first. Release dates appear where the publisher supplies one. A search, verdict selection or **On this PC** narrows the counts. Identical publisher and built-in records appear together under **All enabled**. Different hashes, conflicting decisions, personal entries and community claims remain separate. Select an individual catalog to inspect its original records. Drag the dotted divider to resize the details, or double-click to reset it.

Use **Map series** when adding personal entries, or set the optional `family` field in shared and personal files. Entries without a series appear under **Uncategorized**.

For Xnd Hero Siege, open the source in LobbyWatch, approve the ZIP download and choose a version. LobbyWatch extracts only that map to a staging folder. Choose **Add to maps** to approve a verified copy. A new version with matching Hive provenance, filename and map title can earn local trust on this PC. A different file claiming a version already signed in the catalog cannot use that path to override it. If you downloaded the ZIP separately, extract the desired `.w3x` for a normal hash check.

**Direct Strike** shows a patch announcement and a link to the publisher’s Hive page. Use **Catalog updates → Direct Strike → Check selected** or **Check enabled** to request the latest patch. **Version only** carries no hash and cannot verify a file.

## Signed definitions feed

LobbyWatch uses [the signed GitHub feed](https://raw.githubusercontent.com/g3v0/lobbywatch-definitions/main/definitions/bundled.json) automatically. Open **Advanced mode → Catalog updates**, select **LobbyWatch** and choose **Check selected** to check immediately.

If GitHub’s raw file host returns a temporary HTTP error, LobbyWatch requests the same `bundled.json` from GitHub’s Contents API once. Both routes use the same signature and revision checks. A custom mirror never switches to GitHub automatically.

To use a mirror, enter the direct HTTPS URL of its signed `bundled.json` under **Signed feed…** and choose **Save address**. Clear that field to use the first available address from `LOBBYWATCH_DEFINITIONS_URL`, `definitions-url.txt` beside `LobbyWatch.exe`, or the built-in GitHub feed. Restart after changing the file or environment.

While monitoring, LobbyWatch checks the enabled feed about every 30 minutes and verifies the response with its embedded public key. If the signature is invalid, the revision is older, or the feed is offline, LobbyWatch keeps using the catalog it already accepted. The LobbyWatch row shows the saved revision. Disabling that row suspends its signed decisions, including known cheats, until re-enabled.

A trusted release may carry `latest_checked_utc` when the listed HTTPS publisher source was successfully checked and this version was confirmed as its latest release. Use UTC with a trailing Z and at most one such entry per family. Omit it for mirrors, partial results or an unavailable source. A later fetch of the signed file does not extend the 30-minute window. Existing catalogs without this field continue to identify exact hashes. Older clients that do not recognize the field keep their last accepted definitions.

## Sharing a community catalog

Host a **My catalog** export or an unsigned `releases.json` as a direct HTTPS file. Share the raw file link. **Add link** takes a local label and that address. A subscription shows claims and links, including stable Hive pages or Discord channel links that the author has permission to share. Opening a community link requires confirmation. Keep expiring attachments, private posts and credentials out of shared files.

The client accepts schema 1 lists and schema 2 or 3 release lists with up to 10,000 entries and 4,000,000 bytes per list. It ignores series metadata from community subscriptions. Supply a name, SHA-256 and classification for each entry. The optional SHA-1 supports display and search. See [the personal format](../contracts/catalog.schema.json) and [the release format](releases.schema.json). Use HTTPS for clickable sources and downloads. Serve the file without redirects. An optional positive integer `revision` protects against accidental rollback. Increment it whenever entries change. A versioned list cannot revert to an unversioned one. Each successful response replaces only that subscription.

Community checks run about every six hours while monitoring, with a 15-minute retry delay after failure. Recipients can also use **Check selected**. A community file cannot grant official status, change a verdict, supply an advertised identity, schedule map downloads or provide a publisher check time. **Import** is a separate, confirmed action that copies personal decisions into the local catalog.
