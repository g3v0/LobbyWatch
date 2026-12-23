# Local interfaces

The desktop app uses a local helper to identify files opened by Warcraft III. Catalog subscriptions and manual replay recovery use the network as described in the user guide.

## Open-handle helper (`LobbyWatch.HandleProbe.exe`)

The monitoring helper accepts newline-delimited JSON over a random, current-user-only named pipe.

- **Request:** `pid`, `started_ticks`, `root`, and optional `executable` and `process_name` checks.
- **Response:** `complete`, `error`, `error_code`, process identity, and `maps` (each with canonical path, handle count, and volume/file identity).

Only `complete: true` snapshots establish absence. Native query failures, timeouts, and PID reuse are reported explicitly; the parent terminates only its own stalled helper process.

## Desktop catalog

The desktop catalog is stored in SQLite (`catalog.sqlite`). Import and export files follow `catalog.schema.json`; application validation additionally requires an HTTP(S) source URL for trusted releases. Known-cheat and trusted records can coexist for the same SHA-256, with known-cheat presentation taking precedence.

## Catalog subscriptions

**Catalog updates → Add link** accepts direct HTTPS URLs of shared personal exports or unsigned release lists. Use a raw JSON file without redirects. An author can add a positive integer `revision` next to `schema_version` and optional `family`, `publisher`, `sha1` and `download_url` fields on entries. Supply stable HTTPS links for sources and downloads. Omit private channel references and temporary attachment links. Increment the revision for every change. Each list is a full replacement, limited to 10,000 entries and 4,000,000 bytes.

Community claims only provide information. They cannot influence publisher comparisons, lobby identity or personal trust. Importing decisions is a separate, confirmed action. A failed update leaves the previous list available.

**Signed feed** accepts only an authenticated LobbyWatch `bundled.json` envelope. LobbyWatch uses the first nonblank address in this order.

1. The profile’s **Signed feed…** override
2. The `LOBBYWATCH_DEFINITIONS_URL` environment variable
3. A single URL in `definitions-url.txt` next to the application
4. [The built-in GitHub feed](https://raw.githubusercontent.com/g3v0/lobbywatch-definitions/main/definitions/bundled.json)

Clear the profile override to resume the default selection. An invalid explicit address reports an error and leaves the current definitions in place. Only a valid signature and an acceptable revision can replace them.
