# LobbyWatch user guide

## Find a task

| I want to… | Where to go |
| --- | --- |
| Install LobbyWatch or choose my map folder | [Getting started](#getting-started) |
| Check a lobby or choose a map to host | [Custom Games and Create Game](#monitoring-lobbies-and-create-game) |
| Understand a warning or compare hashes | [Reading the verdict](#verdicts-warnings-and-map-evidence) |
| Review downloaded files, duplicates or missing maps | [Folder review](#review-a-folder) |
| Switch modes, detach windows or check shortcuts | [Interface and navigation](#simple-and-advanced-modes) and [keyboard shortcuts](#keyboard-shortcuts) |
| Change lobby icons, host warnings or notifications | [In-game icons](#lobby-icons-and-host-warnings) and [desktop alerts](#badge-placement-and-notifications) |
| Check which maps and editions LobbyWatch can verify | [Supported maps](SUPPORTED_MAPS.md) |
| Browse releases or change map sources *(Advanced)* | [Map catalogs](#map-catalogs) and [catalog updates](#catalog-updates) |
| Look up a player, edit notes or open the HUD | [Players and displays](#players-game-hud-and-displays) |
| Understand a result or import an older game *(Advanced)* | [Match history](#match-history-and-post-game-review) and [replay options](#replay-options-and-map-standing) |
| Update the app or return to the previous build | [Updates and rollback](#app-and-definition-updates) |
| Fix a connection problem, read exit logs or back up data | [Troubleshooting](#troubleshooting-and-data-storage) |

Expand **Show…** beside a task to see the controls. The examples use sample folders and player records. In **Settings**, press **Ctrl+F** to search for an option.

## Getting started

### Install and verify the download

1. On Windows 10 or 11 x64, [download the latest stable LobbyWatch ZIP](https://github.com/g3v0/LobbyWatch/releases/download/v1.13.18/LobbyWatch-v1.13.18-win-x64.zip). The ZIP includes .NET and this guide.
2. To verify the ZIP, open the [SHA-256 checksum](https://github.com/g3v0/LobbyWatch/releases/download/v1.13.18/LobbyWatch-v1.13.18-win-x64.zip.sha256). In PowerShell, run `Get-FileHash .\LobbyWatch-v1.13.18-win-x64.zip -Algorithm SHA256` from the download folder. Compare the hash with the first value in the checksum file. Discard the ZIP if they differ.
3. Choose **Extract All** in File Explorer. Use a new, writable folder and keep `runtime` beside `LobbyWatch.exe`. Open `LobbyWatch.exe`. Windows SmartScreen may warn you because the executable is unsigned.

Already have LobbyWatch? See [upgrades and rollback](#app-and-definition-updates).

### First launch

1. Review [what LobbyWatch reads](WHAT_LOBBYWATCH_READS.md). Leave **Monitor Warcraft III** on for live lobbies, or turn it off for local file checks only.
2. Confirm the folder where Warcraft downloads maps. The default is `Documents\Warcraft III\Maps\Download`. You can change it under **Settings → Maps**.
3. Choose your overlay, HUD and match review preferences. Select **Start LobbyWatch**. You can revisit these choices in **Settings → Run setup…**.

<details>
<summary>Show the three setup screens</summary>

![Step 1 of setup with Monitor Warcraft III enabled and the option to check folders while paused](images/setup-welcome.png)

![Step 2 with Choose folder next to the example download path and Offer map updates on startup switched off](images/setup-maps.png)

![Step 3 with separate switches for lobby information, the players HUD and post-game review above Start LobbyWatch](images/setup-displays.png)

</details>

### Try a first check

**With Warcraft closed**, open **Check folder** in the sidebar. Review the prefilled path and choose **Start check**. Open a category to see individual files. Checking alone leaves your files in place.

<details>
<summary>Show where to choose a folder and start a check</summary>

**Browse…** changes the folder for this check only. **Use download folder** returns to the path you set in **Settings → Maps**.

![Check folder with the example path, Browse, Use download folder and Start check](images/simple-folder-path.png)

</details>

**With Warcraft open**, highlight a listing in **Custom Games**. On **Current**, select **Details** to compare what the host advertises with the files on your PC. Use **History** to revisit a lobby. To check a map before hosting, select its file in **Create Game**.

Live game readers support Warcraft III **3.0.1.24371**. Local file checks and replay import work independently of the game build.

![Folder check comparing a flagged file with an official copy already on disk](images/getting-started.png)

---

## Interface layout and modes

### Simple and Advanced modes

In Simple mode, **Current** puts the map verdict above the roster. **Players (5/8)** means five of the eight playable seats are occupied. Computers, closed slots and observers are excluded from the count. Open seats show *Empty* with a faded square when Warcraft reports the color. Older games without seat information show only the recorded player count.

The **Notes** column previews each private note next to the pencil. Click the pencil, double-click the row or select it and press Enter to read the full note, edit it or change the rating. Your own row and players without a verified BattleTag have no pencil.

**History** on the left shows previous lobbies and map files. Choose **View details** for the map evidence and players grouped by team. Use **View players** to edit notes and ratings. If no players were recorded, the app says so. Use **Back to history** to return to the game you selected. A BattleTag search in Advanced mode only filters the Advanced roster.

In Simple mode, **Alt+1** opens Current, **Alt+2** opens History and **Alt+3** opens Check folder. While waiting for Warcraft, you can also choose **Check downloaded maps…** on Current. When monitoring is paused, that button changes to **Resume monitoring**. Switching tabs keeps the window the same size. Each mode remembers its size while the app is running.

![Current map and live roster in Simple mode](images/monitor.png)

Turn on **Advanced** above Settings to see the current card, history list and inspector together. In Advanced, **Alt+1** through **Alt+4** open **Map monitor**, **Players**, **Matches** and **Local maps**. Under **Maps**, use **Check folder** below **Local maps**. Under **Definitions**, use **Map catalogs** to browse releases and **Catalog updates** to manage sources. Under **Debug**, open **Custom games** for live listings or **Game status** for connection details. Use **Columns…** in Matches to choose which fields to show. **Settings → Monitoring** gives you individual monitoring controls. Turn **Advanced mode** off in the sidebar to return to the compact layout. LobbyWatch remembers the mode. Switching modes keeps your monitoring permissions, map evidence and ratings unchanged.

### Navigation, detached windows, and tray behavior

- Switching pages keeps your filters, selections, and unsaved player notes in place.
- Choose **Open in window** to detach **Check folder** in either mode or a workspace such as **Players** in Advanced. Close that window or choose **Bring back** to return it to the app.
- Open **Settings** and press **Ctrl+F** to find a setting by name or option. Press **Enter** for the first match and **F3** for the next. **In game** covers lobby icons, notes and the HUD. **Displays** covers the desktop badge.
- **Unsaved changes** in the Settings footer takes you to the next edited field. Right-click an accent’s **Edit** button to read its exact color value. **Reset page…** asks for confirmation before restoring defaults on the current tab. Check the pending edits before saving. Other tabs, files, player notes and history stay intact.
- In **Settings**, a blue dot marks each unsaved edit and each tab that contains one. **Apply** saves changes across all tabs and keeps the dialog open. **Save** saves and closes it. **Cancel** discards edits made since the last save. The mouse wheel scrolls the page and leaves dropdown choices and numbers alone.
- Under **Settings → General → Main window**, configure window buttons independently:
  - **When minimized (−):** **Minimize to taskbar** (default) or **Minimize to tray**. Both keep monitoring active.
  - **When closed (×):** **Close application** (default) or **Close to tray** (keeps monitoring running).
- Double-click the notification-area icon to reopen LobbyWatch. Choosing **Exit** from the tray menu always quits (checking for unsaved player notes first).

<details>
<summary>Show Settings → General and unsaved edits</summary>

Here, **When closed** has changed to **Close to tray**. The dot on **Maps** means there’s another change on that tab. Choose **2 unsaved changes** to find it.

![General tab with Close to tray selected, blue dots beside edited settings and two unsaved changes next to Reset page](images/settings-general-pending.png)

</details>

### Built-in context help

Right-click any history row, table cell, column header, or status value to read its full text. Right-click a button or action—including disabled ones—to see what it does or what it needs before it can run. Press **F1** (or click **Help (F1)**) for page or control help, and **Shift+F10** or the Menu key for keyboard context help. Press **Esc** or click outside to dismiss a help popup. Search and note text fields retain standard editing menus.

### Keyboard shortcuts

| Where | Shortcut | Action |
| --- | --- | --- |
| Main window (Simple) | **Alt+1** / **Alt+2** / **Alt+3** | Switch to **Current**, **History**, or **Check folder** |
| Main window (Advanced) | **Alt+1** – **Alt+4** | Switch to **Map monitor**, **Players**, **Matches**, or **Local maps** |
| Pages with search | **Ctrl+F** | Focus the search or filter box. In **Settings**, press **F3** for the next match. |
| Any page | **F1** / **Shift+F10** | Open page help or keyboard context help for the focused control |
| Players / Match review | **Ctrl+S** | Save the current player’s private note, rating, and Avoid flag |
| Check folder (Review) | **Alt+Left** / **Alt+Right** | Move to the previous or next result without changing checkmarks |
| Check folder (Guided cleanup) | **Space** / **Ctrl+A** | Toggle the highlighted file’s **Pick** box / select all eligible files |
| In Warcraft III | **Ctrl+Shift+G** | Toggle the in-game **Players HUD** |
| Players HUD | **1–5** / **Space** / **F2** | Select the matching cell first. Use **1–5** in **Rating**, **Space** in **Avoid**, or **F2** in **Note**. **Enter** saves a note and **Esc** cancels the edit. |

---

## Monitoring lobbies and Create Game

### Current card vs History

The top card follows Warcraft III. It shows **Waiting for Warcraft III** before the game starts and **Monitoring paused** when you pause. Choose **Resume monitoring** to follow the game again. Simple shows the map name and verdict. Advanced also shows the lobby, host and **Saved as** filename when known.

- In Advanced, **Lobby players** shows the current roster count when available. It opens **Players → Current lobby / match** and clears the player search so the whole roster is visible. An unsaved note stays open, even in a detached Players window.
- **Details** (**Inspect current map** in Advanced) explains the current card’s verdict with the available hashes, matching sources and file checks.

Open **History** in Simple mode or use the list below the map card in Advanced. **View details** opens the *selected history row*. In Advanced, selecting a row updates the **Details**, **Players** and **Raw text** tabs on the right. The map card stays on the live game.

Choose the **Players** tab in the Advanced inspector to see the selected game's roster grouped by team. Each row shows the BattleTag, recorded slot color and any saved note. **My rating** shows your score out of five with matching filled and outlined stars. **Game ELO** shows the reported value or an earlier value marked **Last known**. Hover over the row for the ELO source and date. Select a player and choose the pencil to edit their private note, rating or Avoid flag.

An official map’s history card shows **Official release (Verified)** when LobbyWatch has matching local file evidence, or **Official release (Advertised)** when identification rests on the recorded hash alone. **Wrong file in use** takes priority when Warcraft used a file with a different hash from the one the host advertised. The **Selected history entry** heading identifies the row and time you’re inspecting, even if the current lobby has the same name. Open **Details** to see other local files with the same filename or in-game map title.

<details>
<summary>Show verified and advertised maps in History</summary>

The first two lobbies show the same version. LobbyWatch verified the first against a local file. For the second it has only the advertised hash.

![Simple History with the lobby filter and search above the list and View details and View players below it](images/simple-history.png)

</details>

An engraved scene spans each history card and fades behind the map name and verdict. Verified publisher releases also show the map family's lettering where space permits. A forked road marks a reviewed unofficial variant, a torn chart marks a file that needs attention, and a broken seal marks a known cheat. A gold **Win** or violet **Loss** pennant shows your recorded personal result for that played game. A detail in the verified map engraving picks up the same colour.

- On narrow History cards the map and time share a line. The verdict moves below them. Right-click the card for the full map name and file details.
- **Highlighted** and a dashed outline mark a lobby you selected in the list. Joining it replaces that entry. By default LobbyWatch keeps only your latest highlight alongside joined/played lobbies—uncheck **Settings → Maps → Keep only the last highlighted lobby in history** to retain earlier highlights.
- **Played game times** default to both start and end times. Change this under **Settings → Maps → Played game times** (**Start only** or **End only**). A tilde (`~`) indicates a time estimated from a replay’s save time and duration; right-click the card to see the time source.
- Filter history to joined or played games, or switch the filter to **Local map files**. Search matches lobby names, hosts, filenames, results, and hash prefixes. **Ctrl+F** focuses search. **Esc** or the **×** inside the search box clears it. The button appears while the box contains text.
- **Details** shows the verdict under the lobby name. Expand a file with the arrow beside its name to see and copy its full path and hashes. The folder button selects that file in Explorer. Expand **Same-name files** to compare other local copies.

### Local map files view (in History)

When you switch the History filter to **Local map files**, identical map files (same SHA-256) are grouped into a single steady entry. Enable **Settings → Maps → Show map location counts** (off by default) to display how many copies share that hash. Grouping never deletes files or hides changed files, conflicting verdicts, or hash failures; **View details** lists every path.

Use **Settings → Maps → Choose map folder…** to change Warcraft’s download folder, or **Settings → Maps → Choose Warcraft executable…** if the game path is not detected automatically.

<details>
<summary>Show Settings → Maps, including the download folder and history options</summary>

![Maps tab with separate buttons for the map folder and Warcraft executable, followed by history and search options](images/settings-maps.png)

</details>

### Joining a lobby and mid-game behavior

- **Pause monitoring** pauses automatic game observation without blocking manual file checks.
- You can open LobbyWatch inside a lobby. The next populated room update supplies the room, host and players. A quiet room can stay unknown until someone joins or changes a slot.
- Open LobbyWatch during a match and leave menu following enabled. Once Warcraft writes more of its temporary replay, LobbyWatch can show the room, host, map and identified players. **Replay map SHA-1** identifies the digest in the recording. The start time can stay unknown if you missed the lobby.
- Restarting LobbyWatch can reopen the same history entry and its saved file evidence. When it has the recording from both runs, LobbyWatch checks the match opening, including Warcraft’s random seed. If it missed that opening the first time, it checks the Warcraft process, room, map, roster and timing. An ambiguous match gets its own entry.
- When joining, Warcraft may save a download as `map~1.w3x` beside an older copy. During that lobby stay, LobbyWatch can identify the file through Warcraft’s open map handle or by verifying the path Warcraft reports after the lobby settles. An open handle supplies both the path and the Windows file ID. If several maps are open, the settled lobby path can identify which handle belongs to the lobby.
- If a hash was read while highlighting the listing and cannot yet be confirmed for the joined room, the card shows **Lobby map unconfirmed** until local verification completes. **Details** displays **Selected listing SHA-1** separately from the loaded file.
- Leaving before the game starts lets you highlight another listing immediately, while a previously joined lobby keeps its **Joined** stage in history.
- During countdown, loading and play, LobbyWatch keeps following the game and shows any completed map verdict. Automatic map file checks pause during this time. Simple mode explains this in **Details**. Advanced mode also shows **Checks paused** on the card.

### Checking a map before hosting (Create Game)

On Warcraft’s **Create Game** screen, clicking a map in your maps folder shows that exact file’s hash-verified verdict on the current card, desktop badge, and **Details**. **Details** lists any other local copies sharing its name. This uses **Settings → Monitoring → Follow the lobby highlighted in the game list (experimental)** on the supported Warcraft build.

### Monitoring settings (Advanced mode)

Open **Settings → Monitoring** in Advanced mode to configure how LobbyWatch reads game state:

- **Follow Warcraft menus and lobbies** — listens receive-only to Warcraft’s local menu WebSocket on this computer.
- **Wait for my confirmation before connecting to a new session** — when enabled, LobbyWatch displays an **I’m in Custom Games** button instead of connecting automatically. Click it once per game session after entering Custom Games or a lobby.
- **Check local map files and completed downloads** — verifies the current lobby’s map file and completed downloads (bounded to the configured root; never walks the entire download tree during normal monitoring).
- **Follow the lobby highlighted in the game list (experimental)** and **Read each listing's advertised map hash from the game** — read highlighted lobby selection and advertised SHA-1 hashes on the supported Warcraft build.
- **Check intervals:**
  - **List icons (ms)** controls how quickly icons follow rows in Custom Games and Create Game. The default is 120 ms, adjustable from 60 to 300 ms. Slow or unsuccessful reads take longer.
  - **Listing hashes (ms)** controls how often LobbyWatch checks batches of advertised map hashes in Custom Games. The default is 250 ms, adjustable from 125 to 1,000 ms. Checks wait for fresh listings.
  - **Highlighted lobby (ms)** controls how often LobbyWatch checks the selected row in Custom Games. The default is 500 ms, adjustable from 250 to 1,500 ms. Create Game checks the selected file separately at a fixed 500 ms interval.
  - **Final scoreboard (ms):** 250–5,000 ms (default `2,000` ms). Controls how often LobbyWatch reads the in-game final scoreboard during a supported Legion TD match (results are saved once two reads agree, then polling stops).

Choose **Apply** or **Save** to change intervals without restarting. Shorter intervals use more resources. Warcraft controls when new listings arrive. A final scoreboard can be missed if you leave between checks.

<details>
<summary>Show Settings → Monitoring and the check intervals</summary>

![Monitoring tab with switches for menu access, session confirmation, local checks and following the highlighted lobby](images/settings-monitoring.png)

Scroll down to **Custom Games** to find the advertised hash switch and the four intervals.

![Monitoring tab scrolled to the advertised hash switch and intervals for list icons, listing hashes, highlights and the final scoreboard](images/settings-monitoring-intervals.png)

</details>

---

## Verdicts, warnings, and map evidence

### Advertised vs Verified

Warcraft identifies the map in a lobby with a **SHA-1** hash. Publisher lists use **SHA-256**. A hash identifies the contents of a file even if someone renames it.

- **(Advertised)** *(faded badge)* — LobbyWatch recognizes the hash the host advertised. It has no matching file on this PC yet.
- **(Verified)** *(solid badge)* — LobbyWatch checked a file in your maps folder and its hash matches, even if the filename differs or ends in `~1`.

After joining, compare **File on this PC** with **File used by Warcraft** under **Details → Verification**. A matching copy can sit in your folder while the game opens another file. **Different hash** means the game used a different file. **Unconfirmed** means LobbyWatch could not establish the match.

If the room’s hash is unknown, LobbyWatch can still give a verdict for a file it identifies and hashes during the visit. **Details** shows the checked file and any earlier **Selected listing SHA-1** separately.

### Map verdicts

LobbyWatch uses publisher identity and reviewed hash definitions. **Fake map** and **Known cheat** both use red badges and the same notification settings. **Details** shows the evidence.

| Verdict | Meaning |
| --- | --- |
| **Official release** | Exact SHA-256 match against a recorded publisher release (GitHub releases or reviewed definitions). |
| **Fake map** | The hash disagrees with the claimed release, a recent publisher check contradicts the version, or a file claiming a supported series has unknown contents and no identifiable version. Refresh the catalogs and inspect the evidence. This warning alone cannot establish cheat content. |
| **Older version (Unverified)** | The file claims an earlier version and no publisher hash is available for that version. A known release with a different hash still triggers a warning. |
| **Unknown map** | LobbyWatch has no applicable verdict. Independent Legion TD editions such as Crazy, Mega, War and OZLab can appear here when they make no Team OZE claim. |
| **Unofficial variant** | Exact match against a reviewed non-official modification with documented gameplay differences (for example, Endless Ascension 3.4 with original defeat calls disabled). |
| **Known cheat** | A recorded hash identifies this map as a known cheat. Review the selected file before removing it. |

### File identity warnings

Warnings appear separately from content verdicts. When multiple warnings apply, LobbyWatch shows the highest-priority one first:

| Priority | Warning | Meaning |
| --- | --- | --- |
| 1 | **Wrong file in use** *(red)* | The file Warcraft is using has a different hash from the one the host advertised. The main icon shows a red warning even when a separate verified copy exists. |
| 2 | **Hash verification failed!** | A filename or in-game title identifies an official series, but the file fails the release check. A confirmed cheat keeps the **Known cheat** verdict. When the advertised SHA-1 cannot be compared, LobbyWatch needs the downloaded file’s SHA-256. |
| 3 | **Same name, different file** *(blue)* | Another local file shares the lobby’s original filename with different bytes. Omitted when all copies are verified publisher releases. |

### Reading Evidence and Details

Click **Inspect current map** on the current card (or **View details** / double-click a history row) to inspect the full breakdown:

- **Verification** shows the catalog decision and the evidence for the file on this PC.
- In **This lobby’s map file**, **Observed in use by Warcraft III** identifies the checked file for this visit. **Path reported by Warcraft** can also appear while that path is still unverified. A matching lobby hash identifies a local copy of the lobby file. For a fake map, the comparison also explains that this file differs from the official release. If two copies match and neither can be tied to the visit, both are listed and the path used remains unknown.
- If a different file claims a release you also have locally, the folder button beside **Separate official copy** selects the genuine file in Explorer. Expand **Official release details** to inspect the reference hashes and source.
- **Files with the same name on this computer** shows a verdict under each filename. If multiple copies have the same filename, the folder appears below each verdict. Expand the row for the full location. **Why listed** tells you whether the filename, the in-game title or both matched. **Comparison** tells you whether the contents match by hash. A numbered copy such as `Arena~1.w3x` can share the base name of `Arena.w3x` and contain different bytes. Unhashed files show **Contents not verified**. The arrow also reveals the available hashes. The folder button selects that copy in File Explorer. **Copy as text** includes every path even when the section is collapsed.

Drag the splitter between the list and **Details** to resize them, or double-click the splitter to reset.

---

## Checking local maps

Open **Check folder** under **Maps**. The path starts with the folder from **Settings → Maps**. Edit it or choose **Browse…** for a one-time check. **Use download folder** restores the saved path. Choose **Start check** to check the `.w3x` and `.w3m` files directly inside that folder. You can switch pages while the check runs. The progress bar and **Cancel** stay available.

The results appear under the folder path with flagged files first. Use **All files** to switch views, including **Flagged**, **Updates** and **Browse catalog** when available. Search by map, filename or finding. Double-click a row or choose **Review selected…** to open that file. **Details and paths** shows its hashes and location. **Show selected file** opens its location in Explorer.

Choose **Guided cleanup** below the list to work through the whole folder. The search only filters the displayed rows. In the compact release view, **Details and paths** reveals the download link, publisher hash and destination folder. Checking alone leaves your files and monitored folder unchanged.

Turn on **Advanced** and open **Local maps** to browse folders, search the inventory or include subfolders.

- The first visit checks your configured maps folder. **Refresh** checks again. **Browse…** opens a different folder without changing your download folder setting. If the folder path is shortened, right-click it for the full path. Check **Include subfolders** before refreshing to include nested maps.
- Files start in alphabetical order by **Filename**, even across subfolders. Click **In-game map name** to sort by the displayed title. Turn on **Ignore spaces when sorting** to group names that differ only in whitespace. Click the active heading again to reverse the order. Missing titles stay last when sorting by title. Sorting preserves your selection. Clearing the filter keeps the current order.
- For a large startup update check, choose **Review large folder…** to confirm the recursive scope before hashing. If the selected scope contains more than 10 GB of map files, check the path before choosing **Continue**. **Don’t ask again** applies to that folder and the current subfolder setting. **Cancel** stops the read and keeps completed results.
- Check **Verdict** beside the filename. Select a row to see and copy the full SHA-256, SHA-1 and path beside the map details. On wide windows, a resizable **File hashes** column also shows both hashes. Hash search works at any width. LobbyWatch calculates both in one pass and reuses hashes for unchanged files. Drag the divider above the preview to resize the details pane.
- The in-game name can differ from the filename. LobbyWatch reads **Map info** first and follows any title reference into **Map strings**. It falls back to the **Map header** if that fails. Some releases reuse an older header. In **Advanced mode**, Local maps and Folder check show that header separately when it differs. The difference alone has no effect on verification.
- Select **Map preview** or **Loading screen** below the list. By default, images load automatically only for verified publisher releases, including older releases. Choose **Load image** to view one image on demand. **Settings → Maps → Local map images** also offers **Never** and **All maps** for automatic loading. Descriptions and loading text remain available in every mode.
- Open **Reader stats** to see how many titles used the cache and how many the isolated map reader opened. **Re-read titles** bypasses the title cache once for the selected folder and reuses unchanged hashes. Compare with a normal **Refresh**. The overhead estimate includes startup, scheduling and transferring results. A separate line measures the last selected map. No timing requires turning off isolation.
- In **Filter** (**Ctrl+F**), every word must match somewhere in the same row. Words can appear in any order across the in-game title, relative path, hashes and verdicts. Try `"River Crossing" ~1` to require the phrase and a numbered filename. Turn off **Search for each word separately** under **Settings → Maps** to search for the entire line.
- Press **Esc** or click the **×** inside the filter box to reset the search. The search only changes which files are visible.
- In **Advanced mode**, use the arrow beside **Official publisher** to browse the series. The arrow beside **Official release** opens the exact SHA-256 in **Map catalogs**. On a fake map the official source identifies the reference used for comparison.

### Review a folder

In **Local maps**, choose **Check entire folder…** to include files hidden by a filter. **Include subfolders** applies to this check. The sidebar’s **Check folder** always checks just one folder. Unchanged files can reuse recorded hashes.

**Check entire folder…** opens on **Needs attention** with details expanded. It adds a grouped summary and batch moves for older releases. Click a total above the table to filter the results. **Renames** shows verified copies with a different filename. **More views** includes **Needs attention**, **Check errors** and **Browse catalog**. A file can appear in more than one view. **Flagged** counts the whole folder. Even if there are no check errors, individual maps can still have warnings. From the sidebar review, **More views → Check a saved download…** lets you verify a downloaded file.

Choose **Guided cleanup** to work through the suggestions in order. Check the **Pick** boxes beside the maps you want, or choose **Select all** for every eligible map in the current step. **Space** toggles the highlighted row and **Ctrl+A** selects all in the table. Skipped files, uncertain findings and blocked renames stay out of the batch. **Clear** returns to single-file actions.

The action button shows how many maps you checked. Review the list and confirm once for the whole batch, including any later pages. **Cancel** keeps your selection. Sorting preserves checkmarks. Switching steps or checking the folder again clears them. LobbyWatch rechecks each file before changing it and refreshes the folder once after the batch. A failed change leaves the other completed changes in place.

1. **Flagged files** lets you review the evidence for each warning. For a fake map or known cheat, choose the Recycle Bin or **Quarantine…**. Quarantine preserves subfolders under `Quarantine` in the checked folder. It adds `.disabled` so the file stays out of the map list. To restore a copy, move it back and remove the final `.disabled` extension.
2. **Restore names** offers the publisher’s filename for a verified copy. For example, moving a fake `River.w3x` frees that name for an official `River~1.w3x` or `River (2).w3x`. A filename that is still taken blocks the rename.
3. **Missing maps** offers the newest stable release on file when there’s a single clear replacement for a flagged map. A signed warning can identify the series even if someone renamed the file. The details keep the original version claim for comparison. If you already have the suggested release under any filename, the suggestion disappears. Check the releases you want and choose **Get maps…**. After confirmation, LobbyWatch downloads direct files, verifies each publisher SHA-256 and adds matching files under their official names. When only a publisher page is available, it opens in your browser. Save the maps there, then check those releases and choose **Check downloads…** to select the saved files together. LobbyWatch matches them by hash regardless of order. For other releases, choose **Browse catalog**.

<details>
<summary>Show the three Guided cleanup steps</summary>

**1. Flagged files.** Select a row to read the finding. Use **Pick** to include a file in a batch.

![Flagged files with Pick boxes and actions to quarantine, recycle or skip the selected file](images/cleanup-flagged.png)

**2. Restore names.** Compare **Filename** with **Official name** before choosing **Rename…**.

![Restore names comparing Legion TD 11.4 with a numbered filename and the publisher’s original filename](images/cleanup-rename.png)

**3. Missing maps.** In this example, use **Download in browser…**, then **Check download…** to verify the saved file.

![Missing maps with the suggested Legion TD 11.5 release, its source and the Check download and Download in browser buttons](images/cleanup-missing.png)

</details>

Use the arrows or press **Alt+Left** and **Alt+Right** to move between results without changing your checkmarks. **Skip** leaves the checked maps alone and advances to the next suggestion. With no checkmarks, it skips only the highlighted row. Choose **All files** to browse and resume later in the same window. **More views → Missing maps** also works outside the guide. **Finish review** summarizes changes, unreadable files and remaining warnings. **Review again** includes skipped suggestions. A folder with zero warnings can contain unverified maps.

**Check download…** reads one saved map. If its SHA-256 matches a recorded publisher release, review the destination and both hashes before choosing **Copy to folder**. The destination is the folder you checked, normally Warcraft III’s Maps\Download folder. LobbyWatch keeps the original download and refuses to overwrite a file. If you saved directly into the checked folder, choose **Re-check folder** instead.

**Hash pending** means the name suggests a version whose publisher hash is missing. A version number cannot verify a file.

**Hive Workshop** opens inside LobbyWatch from Folder check and Map catalogs. On the Direct Strike and Tower Survivors pages, LobbyWatch scrolls to the map’s own **Download** link and outlines it in blue when it finds a single match. Click the link, review the filename and source at the bottom of the window, then choose **Save and check**. Each download has its own folder, so an existing file in Windows Downloads won’t change its name.

- **Publisher hash matched** means the file matches a recorded release.
- **Trusted from Hive** means LobbyWatch recorded the file on this PC after following the supported map’s download link to Hive’s file host. A new version can be trusted locally while its publisher hash is pending. For a ZIP, confirming the version check can save trust even if you decline the copy. To revoke local trust, open **Map catalogs → My catalog → View my entries**, select the file and choose **Remove entry…**.
- **No matching publisher hash** means the file hasn’t been verified and didn’t qualify for local trust. Use **Show download** to find it or **Copy SHA-256** to share its fingerprint for review. Ads, forum attachments and files selected manually can’t establish Hive trust.

Choose **Add to maps…** to review the destination and confirm the copy. Folder check uses the folder you checked. Map catalogs uses your Warcraft III map folder from Settings. LobbyWatch checks the file again before copying and never overwrites a map.

If Hive keeps asking you to verify your browser or WebView2 is unavailable, choose **Open in browser**. Save the file in Downloads and use **Check download…** in Folder check. WebView2 keeps a separate profile in `%LOCALAPPDATA%\LobbyWatch\HiveBrowser`. Session cookies stay there. Automatic checks have no access to that session. Downloads stay in `%LOCALAPPDATA%\LobbyWatch\HiveDownloads` until you remove them.

Click **Finding** to sort by priority or choose **In-game map name** or **Filename** to sort by name. Click again to reverse the order. The lower pane follows the selected file. LobbyWatch asks for confirmation and checks the files again before renaming, moving or recycling them.

- **Fake map** means the file differs from the publisher’s records. It can be an unofficial edit. The warning alone doesn’t prove cheating. **Show selected file** highlights the selected map in Explorer. **Show official copy** highlights the matching publisher file when you already have it.
- **Unlisted file** means the name suggests a series but its file hash is absent from the release list. Missing history alone never enables recycling.
- **Tower Survivors 1.26 2x** describes a 2x variant of 1.26. The multiplier stays separate from the release number. If the file matches no known official release or reviewed variant, Local maps shows **Fake map** and Folder Check shows **Unlisted file**. A separate claim to an exact official filename or title still gets checked against that release.
- **Official download…** shows the version, website, link and SHA-256 before opening a link. If the name is taken, save elsewhere or move the unwanted file first. When the filename and in-game name disagree, **Publisher releases…** may open a shared publisher page without choosing a version.
- **Recycle fake…** asks you to check **Keep** and **Recycle**. When the files share a folder, it appears once below the filenames. **Cancel** is the default. LobbyWatch checks the files again before moving anything. Outside the guide, recycling a fake may prompt a separate download offer. **Skip download** leaves the completed move in place. Choose **Re-check folder** to check the same folder and subfolder selection again.
- **Known cheat** identifies a file with recorded cheat evidence. An unfamiliar filename alone never enables recycling.
- **Duplicate** identifies identical copies. Use **Show kept copy** and **Show selected file** to inspect their locations. Both files must still have the same SHA-256 before recycling.
- **Older** shows verified files with at least three newer stable version numbers in the catalog. Betas do not count. Letter revisions and hotfixes of the same number count once. Move one file at a time in Simple. In Advanced, open **More views → Folder summary** for a breakdown of suggestions. Use **Choose files…** to review several at once. Use **Select all**, **Clear all** or **Select one series…** when several series are present. Selecting a series replaces the selection. Check the count before confirming. LobbyWatch preserves subfolders under `older`, skips files already there and never overwrites a destination.
- **Official · rename** offers the publisher’s original name for a verified numbered copy. **Name taken** leaves both files alone.
- **Updates** lists newer releases for verified installed maps, including a final release after a beta. A **Newer release** can come from cached data or an incomplete scan. Refresh the publisher list to check for newer files. **More views → Browse catalog** includes other missing releases with a publisher link. Search by map, version, filename or publisher. This search only filters the catalog. A **Listed release** may have a newer version.

Under **Settings → Maps**, **Refresh publisher list** checks for new release metadata. **Offer map updates on startup** is off by default. With monitoring and local file checks enabled, it checks the configured download folder and subfolders while Warcraft is closed. An older verified installation and a recent publisher check can make **Map updates** appear on Map monitor. Open it to review the available versions, publishers and websites. No files are downloaded or installed automatically. After saving a map, **Re-check folder** opens the full results for the same folder and its subfolders.

<details>
<summary>Show Settings → Maps → Publisher releases</summary>

Scroll past **Local map images** to find the startup switch and **Refresh publisher list**.

![Maps tab scrolled to Load automatically, Offer map updates on startup and Refresh publisher list](images/settings-map-updates.png)

</details>

For a separate JSON report, open PowerShell in the extracted folder and run `.\runtime\LobbyWatch.Cli.exe --review-folder ".\Maps\Download" --recursive`. Omit `--recursive` for only that folder. Add `--refresh` to check the publisher and signed feed. The command uses a temporary catalog with bundled data and never changes map files. The report leaves out personal trust entries.

For one map, `.\runtime\LobbyWatch.Cli.exe --check-source ".\Maps\Example.w3x"` refreshes publisher information and reports the local SHA-256 and any matching release. Both commands are optional. You can review maps in the desktop app without opening a terminal.

---

## Custom games and map catalogs

In **Advanced mode**, look under **Debug** in the sidebar for listings and connection details.

- **Custom games** shows live advertised listings. Keep **Follow Warcraft highlight** on to track Warcraft’s selection, or turn it off to inspect rows independently. Use **Pause view** / **Resume view** to freeze and catch up. **Lobby details** shows what the host advertised. Choose **Pin before download** to save the advertised hash. Download the map in Warcraft, then use **Verify pinned file…** and select your copy. With no pin, **Verify downloaded file…** uses the selected listing. Open **File check** for the result.
- **Game status** shows recent messages and the last observed Warcraft exit. Select a message to keep its details in view as new messages arrive. Choose **Exit details…** for [shutdown diagnostics](#shutdown-diagnostics).

### Map catalogs

Choose a map series on the left. Versions run newest first within each series. A date appears when the publisher supplies one. Use **All verdicts** to filter by classification, or search for a name, version or part of a hash. The counts on the left follow the filters. **Official release** identifies a publisher listing. **Verified** means an indexed copy on this PC matches its SHA-256. **Trusted release** can be your own decision in **My catalog**. Community claims cannot verify a release.

**All enabled** combines matching publisher and built-in entries by SHA-256 and verdict. Different files with the same version stay separate and show a short hash. Select a row to copy the full hashes and inspect its sources. Drag the dotted divider above the details to resize them. Double-click to reset.

Look below **Map details** for **Open source**, **Download** or **Download on Hive…**, depending on the selected release. Choose **Catalog updates** at the bottom of the window to manage sources.

**On this PC** shows indexed SHA-256 matches under your configured Maps folder, including renamed copies. **No match** means the index has no current matching file. Use **Local maps → Check entire folder** to check additional files, then return to the catalog.

<details>
<summary>Show a release in Map catalogs</summary>

Here, **Official release** identifies the publisher’s file. **No match** in the same row means LobbyWatch hasn’t found a matching copy on this PC.

![Legion TD selected in Map catalogs with releases above the publisher, file hashes and local match details](images/catalog-series.png)

</details>

**Add…** next to **My catalog** records a decision by SHA-256. Enter a **Map series** to group related versions together. A blank series appears under **Uncategorized**. To use the fingerprint of a file selected in Map monitor, choose **My catalog → Add from Map monitor…**.

Open **My catalog → View my entries** to inspect your decisions. Select one and choose **Remove entry…** to remove the decision and keep the file. The **My catalog** menu also lets you import and export JSON. A personal export includes your notes and excludes built-in warnings and subscriptions. Importing someone else’s decisions changes your verdicts after confirmation.

## Catalog updates

If LobbyWatch reports unreadable catalog settings, it pauses catalog requests and personal trust. Close the app and preserve the damaged `catalogs\subscriptions.json` in `%LOCALAPPDATA%\LobbyWatch` before restoring a known good copy. If available, check `subscriptions.json.bak` for the source choices and addresses you expect. On restart LobbyWatch validates the restored file before using it. Removing the file entirely selects first-run defaults and can enable checks you had turned off.

**Catalogs** shows your subscriptions and their last successful checks. **Check selected** refreshes one catalog. **Check enabled** also checks enabled publishers. A failed update preserves the last accepted entries.

| Catalog | What it contributes |
| --- | --- |
| LobbyWatch | Signed releases, known cheats and unofficial variants for all covered series. Checks about every 30 minutes by default while monitoring. |
| My catalog | Your own decisions by exact SHA-256. Stored locally. |
| Community | Choose **Add link…** to subscribe to an informational JSON list that updates every six hours by default while monitoring. Community entries cannot verify releases. |

In **Map catalogs**, the LobbyWatch view combines signed definitions, recorded Legion references and enabled GitHub releases. Matching hashes share one row. A warning with only a SHA-256 requires a local file check. Disabling signed matching leaves the recorded references, legacy file warnings and independent publisher checks active.

**Signed feed…** lets you enter a different HTTPS address. Clear the field and choose **Save address** to return to the default. Environment or portable overrides take precedence over the built-in GitHub address. Disabling **LobbyWatch** stops its checks and suspends its signed verdicts until you enable it again.

**Map sources** lists every covered series. Select one to see its publisher links, latest releases with file hashes, and the last successful checks on your PC. Stable and beta versions can both be current.

The frequency dropdown saves your choice immediately. **Manual** stops scheduled requests and keeps saved matches. **Disable** withdraws that source's matches. Select the option marked **default** to restore the original interval. The signed feed has one schedule for all covered series. Choose presets from 15 minutes to daily for that feed, or hourly to daily for each community subscription. Other series have separate schedules only when this PC checks the publisher directly.

<details>
<summary>Show the update schedule for the signed catalog</summary>

Select **LobbyWatch** on the left. Use the dropdown on the right to change its schedule or **Check selected** for a one-time refresh.

![Catalog updates with LobbyWatch selected and the schedule, Check selected and Signed feed controls on the right](images/catalog-updates.png)

</details>

- **Legion TD** and **DBZ Tribute Reforged** each check GitHub about every 30 minutes by default while monitoring. Choose intervals from 5 minutes to daily. Choose **Check GitHub** to refresh one now or **Disable GitHub** to stop its checks and withdraw its direct matches. Signed entries stay available while the signed feed is enabled. **Awaiting hash** means a newly announced file still needs a hash. **GitHub downloads** opens the releases page in your browser.
- **Direct Strike** offers **Check patch** and optional intervals from hourly to daily while monitoring. Existing six-hour schedules carry over. **Download on Hive…** opens the map page inside LobbyWatch. Downloads require your approval.
- **Tower Survivors** offers **Check on Hive** for a manual version check or optional checks every 6, 12 or 24 hours. The version can inform a comparison for 30 minutes. A version alone cannot verify a file.
- For other series, LobbyWatch delivers new hashes through the signed list. **Discord** opens the public community when one is listed. The desktop app does not read Discord channels.

**Checks on this PC** shows how the app checks each map series. The **Publication** field in the details describes how releases enter the signed catalog. **Auto-eligible** releases can qualify automatically. **Manual approval** means LobbyWatch maintainers review new files. **No releases** marks a series with warnings or unofficial variants only. These labels require no action on your PC. All series receive signed updates when the feed is enabled. Checking a catalog does not install maps.

**View maps** opens that series in Map catalogs. Each file has its own source and download actions when available. See [catalog formats and hosting](../contracts/README.md#catalog-subscriptions).

---

## Players, Game HUD, and displays

### Players screen

**Players** lists the current lobby/match roster alongside your **Saved players**, showing your private notes, Avoid flags, recorded W/L/D, win rate, and 1–5 personal ratings. Drag a column header’s right edge to resize it. Each Players tab remembers its own widths. Scroll horizontally to reach columns beyond the window. Select a player and click **Player history…** to view your shared matches.

Open **Players → Hosts** and choose **Repeated fake listings** to see hosts with an active warning. Hosts with the most affected sessions appear first. The warning describes the maps they advertised. It cannot tell you how they played. Choose **Any fake listing** to include hosts whose warnings cleared or who have too few sessions. **All hosts** also includes hosts with only legit listings. Search by BattleTag or sort by fake sessions, fake listings, latest fake, latest listing or BattleTag. Select a row to see why the warning applies and to add a private note or **Avoid** flag.

**Fake** and **Legit** count individual listings, including rehosts. **Fake sessions** shows sessions with a fake out of all qualifying sessions. **Last 5** shows the same count for the five most recent sessions once five are available. **Latest** shows when the newest classified listing first appeared, in local time. Select the host for the first listing, latest fake and legit times, and the number of legit listings that lacked attendance for session credit.

Press **Ctrl+F** and type part of a name to filter the list. A full BattleTag such as `Example#1234` enables **Add player**. The button says **Edit player** if you have already saved a note, rating or Avoid flag for that tag. Click the button or press **Enter** to open the editor. Press **Esc** in the search field or click **×** to clear a filter.

If the list changes while you’re editing, check the BattleTag above your note. If you see **Hidden by search**, choose **Clear search** to find that player again without losing your draft. If you switched lists, choose **Show player**. The save button keeps the end of a long BattleTag visible. Right-click it to check the full name and number. Press **Ctrl+S** to save that player’s note, rating and Avoid flag together. **Remove note, rating and flag** asks for confirmation before clearing those three details. Your match history stays intact.

Game ELO comes from **Matches**. Right-click the figure for its source, date and available starting counters. Your own scores appear in **My rating**. In Advanced mode, **Replay archive** appears for inspecting older standalone imports. Removing an archive entry leaves match history intact.

![Saved players with an Avoid flag, rating and private note editor](images/players.png)

- Your own BattleTag (configured in **Advanced → Matches → Replay options**) appears as **(You)** in match rosters and is omitted from ordinary saved-player lists (type your exact BattleTag to look yourself up).
- Personal ratings are color-coded (1/5 red, 2/5 orange, 3/5 amber, 4/5 light green, 5/5 green), and saved notes adopt that color—including host notes shown in lobby **Details**.
- Under **Settings → General → Player names**, choose whether to italicize the numeric BattleTag suffix (default), the name, or neither.

### Joined lobby

Your personal rating appears at the right edge of a player's name field. A note icon means you have a saved comment. Hover to read it, or click it to edit. Click **+** to start a note. The editor opens on that player's full BattleTag in the HUD. **Enter** saves and **Esc** cancels the edit.

A blue record beside the name shows locally tracked wins and losses, plus draws when present. Each record belongs to the full BattleTag. Your own record can appear too. Hover over the blue record to see the player’s results, early leaves, disconnect reports and latest known ELO with its date. When LobbyWatch knows your BattleTag, the card also shows how **you** did as teammates and as opponents. If a long name leaves too little space, hover over the note button for the short record or open the HUD for details.

The map verdict appears in colored text to the right of the game name, toward the Host field. A long game name moves the verdict just above that line. Ratings, notes and the verdict stay on the lobby while the HUD is open. You can turn them off under **Settings → In game → Joined lobbies**.

<details>
<summary>Show records and note buttons in a joined lobby</summary>

![Joined lobby with blue records and plus buttons for adding notes beside the players’ names](images/joined-lobby.png)

</details>

### Game HUD (`Ctrl+Shift+G`)

While Warcraft III is in front, press **Ctrl+Shift+G** to toggle the in-game player HUD (can be disabled under **Settings → In game → Players HUD**; exclusive fullscreen may hide overlays):

- **This game** — players in the current lobby or match.
- **Last game** — the previous roster, with each player's personal outcome when known and the team outcome as a fallback.
- **All players** — most recently seen players, with instant search across all saved records (click the **×** inside the search box or press **Esc** to clear).

The square beside a name is that player’s Warcraft color for the selected game. Right-click the name to read the color.

On a small screen, the HUD keeps **Side** beside the player names. Scroll down to reach the rest of the roster. On the narrowest screens, **Record** puts the win rate below wins, losses and draws to make room for **Note**. Right-click a clipped note to read the full text.

On all three tabs, hover over **W / L / D** or **Win rate** for the same record card as in the lobby. You can also right-click those cells for details. Records cover all maps. Only wins and losses count toward win rate.

**Last ELO** and the record card show the latest known value. On **Last game**, **Game ELO** gives that match’s reading or marks a prior reading **(last)**. Hover over ELO, right-click it or focus the cell and press Shift+F10 for its date, source, counters and any recorded reason it is missing. The optional **Local skill** column follows the existing Local skill setting.

![Compact player HUD showing the current lobby, Warcraft colors, ratings and notes](images/player-colors.png)

Click a star, an Avoid checkbox or a note to edit it. With the matching cell selected, press **1–5** to rate the player, **Space** to toggle Avoid or **F2** to edit the note. **Enter** saves the note and **Esc** cancels the edit. The triangle beside a player marks your private Avoid flag.

On very short screens the shortcut guide starts collapsed to make room for players. Choose **Show tips** to see the shortcuts. **Hide tips** closes the guide and saves that choice. Drag the header or empty space to reposition the HUD. **Ctrl+Shift+G** closes it. **Esc** cancels a note or clears a search first.

### Desktop badge and alerts

#### Lobby icons and host warnings

In **Settings → In game → Custom Games**, choose **Before lobby name** (the default), **After ping**, or **Off**. This controls row icons in Warcraft and in LobbyWatch’s **Advanced mode → Debug → Custom games** table. In Warcraft, keep listing hash reads enabled. Right-click an icon or host in LobbyWatch’s table to see its details.

An **outlined** icon uses the host’s advertised hash. A **filled** icon means LobbyWatch also verified a matching file on your PC. The default map colors and symbols have the same meaning in both cases.

| Map icon | Meaning |
| --- | --- |
| Green check or clock | Trusted release, with a clock for an older release |
| Red warning or cross | Fake map or known cheat, respectively |
| Orange warning | Needs review or has conflicting evidence |
| Blue globe | The hash matches a reviewed unofficial variant |
| Gray clock | Older or announced version with no publisher hash available |
| Gray up arrow | Newer version that the publisher has yet to confirm |
| Gray question mark | Pending evidence, an unknown map or no recognized claim |

<details>
<summary>Show Settings → In game and the icons in Warcraft</summary>

![In game tab with Before lobby name selected and separate switches for joined lobbies, the HUD shortcut and the map card](images/settings-in-game.png)

![Warcraft III Custom Games with filled and outlined verdict icons before the lobby names](images/custom-games.png)

Compare the filled warning in the first row with the outlined warning in the fourth. The [icon legend](../README.md#custom-games-list-icons) explains each pair.

</details>

The square **host icon** sits beside the round map verdict. It shows your rating from 1 to 5, a blue note symbol for a note alone, or a folded corner on the rating when you saved both. An amber person with a slash means **Avoid**. Hover over the square in the list or beside **Host** in the right pane to see the BattleTag, rating and note. Long notes are shortened here. Read them in full in **Players**. Clicks pass through to Warcraft.

These personal markers work with automatic warnings off. The desktop badge and monitor use a blue person for a saved note or rating.

**Settings → In game → Advanced host warnings** has an experimental switch for automatic warnings. It starts off. Turn it on to show a red person with an exclamation mark for repeated fake listings. A slash on red also means **Avoid**. You can still review hosting history in **Details** and **Players → Hosts** with the switch off.

To see the same icon beside **Host** in Warcraft’s right pane, keep row icons on and enable both **Follow the lobby highlighted in the game list** and **Read each listing’s advertised map hash from the game** under **Settings → Monitoring**. The icon follows the name as you scroll and disappears when the name is clipped or the listing can no longer be confirmed.

With listing hash reads enabled, LobbyWatch counts classified lobbies across the whole list, including ones you never select. It needs a full host BattleTag and a hash confirmed for that listing. Official, trusted and personally trusted releases count as **legit**. **Fake map** and **Known cheat** count as **fake**. Unknowns, ambiguous identities and unresolved findings add nothing. A refresh updates the same listing. A new listing counts separately, even if the same host advertises the same map again.

**Listing** in Custom Games and lobby Details shows the time between the first and latest observations. A listing may have opened earlier or stayed open longer. **Peak** includes the host. The join estimate counts players beyond the host in the first observation and adds later increases in player count. Someone leaving and returning can count twice. People joining and leaving between updates can be missed. LobbyWatch cannot tell from these counts whether the game started.

Legit listings need at least **two players at once** to earn credit. Solo listings and listings with no usable player counts stay in the listing totals and appear under **Excluded from sessions**. They cannot start a session or push a fake out of the recent five. A fake listing counts even if nobody joins.

A session starts at the first sighting of a qualifying listing from that BattleTag. All qualifying listings from the same host in the next ten minutes count together, even after a reconnect or a change of map. Rehosting does not extend the window. The next qualifying listing at or after the ten-minute mark starts another session.

A session counts as fake if **any** of its listings was fake. For example, one fake followed by five quick legit rehosts shows five legit listings and one fake, but contributes only one fake session.

When enabled, automatic warnings start at **three sessions** by default. A host gets a warning if **more than 50%** of all sessions were fake or **at least three of the last five** were fake. The recent check needs five sessions. You can change the minimum for both checks and adjust each threshold. Set the percentage to 100 to disable the overall check or the recent count to 0 to disable the recent check. These settings affect live icons only. The history filters keep their original thresholds.

<details>
<summary>Show Settings → In game → Advanced host warnings</summary>

Scroll below **Players HUD**. Turn on automatic warnings to edit the three thresholds.

![Advanced host warnings switched off with thresholds of 3 sessions, above 50 percent overall or at least 3 of the last 5](images/settings-host-warnings.png)

</details>

These are observations of advertised maps. LobbyWatch cannot tell from the list whether a match started or what the host knew. A new release can be flagged before the catalog catches up. Only you can change **Avoid**.

On **Create Game**, enable highlight following in **Settings → Monitoring**. With **Before lobby name**, each icon fits between the player-count emblem and the map title. **After ping** places it at the right edge of the map row. LobbyWatch checks visible files under your configured Maps folder in the background and reuses their fingerprints while you browse. Two copies with the same title can show different verdicts. Folder and parent-directory rows stay clear.

When you switch apps, **Custom Games**, **Create Game** and joined-lobby icons keep updating wherever Warcraft is visible. Dragging a window across the game hides only the parts it covers. Fully covering or minimizing Warcraft pauses these checks until the game is visible again. Return to Warcraft or its player HUD to use note buttons and record hovers.

If the list icons are missing, right-click **Monitoring** in **Advanced mode → Debug → Custom games**. Its detail keeps the last Custom Games row check for the current LobbyWatch session, including the time and the number of rows measured or the reason the reader could not supply them. You can check it after joining a lobby or starting the match.

#### Overlay timings

If icons flicker or joining feels slow, note the time and keep a copy of `%LOCALAPPDATA%\LobbyWatch\overlay-timings.log`. LobbyWatch writes batches about every two seconds and keeps one previous file (`.previous`) when the current file reaches 512 KiB. Recording starts automatically. The files stay on your PC and contain UTC times, event labels, milliseconds and counts. They omit names, paths, hashes and message contents.

- **FocusAway** and **FocusGame** mark when LobbyWatch releases and regains focus on Warcraft. **FocusHandler** measures the work inside the callback. **FocusQueue** measures how long the icon update waited on the UI thread. **FocusBurst** records a pause for rapid focus changes when it ends. Its `ms` includes the wait for stable focus and `changed` counts the switches suppressed during the pause. Other apps are never named.
- **ListRead**, **ListScroll** and **ListMiss** show row reads, corrections for scrolling during a read and unsuccessful reads. **ListFrame** counts changed positions or icons, pending verdicts and rows without a current listing. **ListMove** repositions existing pixels. **ListPaint** draws a new image.
- **ListAbsent** means the menu reader temporarily lost sight of the list. **ListHeld** means the last measured icons stayed in place during a missed read. They clear on the third consecutive miss, after one second without a fresh measurement or as soon as Warcraft reports a screen change. Hover details need a new measurement.
- **JoinPending** and **JoinRoster** mark the initial lobby update and the first usable roster. **LobbyQueue** measures how long an update waited for LobbyWatch's window. **RoomFirstPaint** marks the first visible player annotation. **FileProbe**, **FileReused** and **FileHash** show work to identify and check local maps.

These times measure LobbyWatch's work. They cannot establish when Warcraft displayed a frame or why it paused.

#### Badge placement and notifications

The default row colors are bright green for trusted releases, orange for review and red for known cheats. In **Settings → Labels and alerts**, each **Edit** button shows the current color and its hex code. Select the button to choose a different color. A publisher-name mismatch has its own orange warning.

LobbyWatch checks advertised hashes in the background. On the supported Windows build it reads the visible row IDs, row positions and scroll offset from Warcraft’s menu renderer. The icons let clicks through and follow the list while you browse or use the Ctrl+Shift+G player HUD. The selected-lobby badge follows your desktop badge settings even when its row icon is visible. Windowed or borderless mode allows Windows to composite the overlay. You can also view the list in LobbyWatch.

Use **Settings → Displays** for the desktop badge and **Settings → Labels and alerts** for notifications.

- **Desktop badge** (click-through overlay while Warcraft is in front):
  - **Show for a few seconds when something changes** (uses **Badge duration (seconds)**)
  - **Show while in the custom game list and lobby**
  - **Never show automatically**
  - Opening the Game HUD shows the badge beside it; enable **Show the map card inside the HUD** to combine them into a single window.
- **Initial display:** Chooses which monitor hosts the badge. If a saved monitor is disconnected, LobbyWatch falls back to a connected display while remembering your preference.
- In **Labels and alerts**, customize verdict labels, accent colors, tray notifications, and sounds. Sounds and extra displays start off. **Live badge preview** updates as you type or pick colors so you can check readability before saving.

<details>
<summary>Show Settings → Displays and the badge preview</summary>

Choose a display and corner, then select **Preview badge (8 seconds)** to try the placement before saving.

![Displays tab showing badge timing, monitor, corner, opacity and the Preview badge button](images/settings-displays.png)

</details>

<details>
<summary>Show Settings → Labels and alerts</summary>

Follow a verdict’s row across to **Tray** and **Sound**. You can enable a notification for one verdict and leave the others quiet.

![Labels and alerts tab with one row per verdict and separate controls for label, accent, tray notifications and sound](images/settings-labels-and-alerts.png)

To start over on this tab, choose **Reset page…**. Review the changes, then choose **Apply** or **Save** to keep them.

![Reset Labels and alerts confirmation explaining that only this page’s draft will change](images/settings-reset.png)

</details>

---

## Match history and post-game review

Turn on **Advanced** and open **Matches**. Monitoring can record a two-team game even when replay autosave is off. Select a game and open **Result evidence** to see where the result came from.

| Status | How to read it |
| --- | --- |
| **Held** | Map review is pending. You may already have a result, such as **Held · Win**, but the game stays out of your record. |
| **Unresolved** | The available evidence does not settle the result. Review the teams and available evidence before entering one. |
| **Ignored** | The game was excluded by a review or an evidence rule. **Under 2 min** identifies an incomplete start. |
| **Cheat map** | A known cheat or a file you marked as a cheat caused the result to be discarded. Use **Cheat-map games only** to see these matches. |
| **Fake map** | The recorded map hash differs from a release claimed by the filename. **Result evidence** explains the mismatch and why the result was excluded. |
| **Draw** | The evidence or a manual review established a draw. An individual early leaver can still have a personal loss. |

If LobbyWatch identified both teams and every player, choose a winner, **Draw / no contest**, **Keep unresolved**, or **Ignore** under **Record result as**, then select **Save result**. Choose **Automatic** and save again to remove your decision. A clear Warcraft score screen can supply a winner even when the Legion scoreboard is missing. An inconclusive score screen leaves the result open. Map review and exclusions still apply.

A recording under two minutes normally counts as an incomplete start. A complete Legion scoreboard can still establish a draw on an official or accepted map when the evidence agrees. Other interruption rules still apply.

A matching replay can add evidence to the same game. A replay alone cannot recreate a missed scoreboard, its awards or its final ELO cells. Without a replay or scoreboard, a length marked `~` is the time LobbyWatch observed, including loading. The length stays blank if monitoring missed the start.

**Shown** follows your filters. **Counted** and **Not counted** cover your full history. Right-click **Not counted** for a breakdown. A result marked **Held** (such as **Held · Win**) stays out of the record while the map needs review. Select the match to see why.

When a match has a recorded map hash, hover over its **SHA-1** to read the full value. Choose **Find in Local maps** when available to search the configured folder for that exact file. A moved or deleted map may have no match. A filename alone cannot identify a file to review.

![Matches showing a game excluded for a fake map, the reason it was not counted and the replay controls below the list](images/matches.png)

### Replay options and map standing

Click **Replay options** to set your Warcraft III replay folder and your BattleTag. Turn on **Auto-import new replays** to check for saves written after you enable the option for that folder. Automatic polling pauses during detected loading and play. Use a manual scan to import or upgrade older replays. Choose **Save options** to keep your changes. With monitoring enabled, post-game replay checks run independently of this folder option. Both stay offline. Post-game checks inspect at most 20 recent files per attempt and retry for up to two minutes without ever launching Warcraft.

<details>
<summary>Show the replay folder, BattleTag and import options</summary>

Enter your full BattleTag in **Your BattleTag** at the bottom and choose **Save options**. The **Player** box at the top filters the match list.

![Replay options expanded in Matches with the replay folder, BattleTag, scan limit, automatic import switch and Save options](images/matches-options.png)

</details>

Each Legion TD game displays its **Map file** standing. A map review under **Record result as** applies to other games with the same hash.

- **Counted** — official or accepted map; contributes to W/L records.
- **Held (Map needs review)** — unrecognized map; results are shown, but not counted until you review the map.
- **Discarded** — known cheat map; excluded from records.

In Advanced mode, **Columns…** lets you toggle and reorder match columns (widths and order are remembered).

### Post-game match review

When **Settings → General → Show match review after a game** is enabled, LobbyWatch opens **Match review** after an observed two-team game without stealing keyboard focus (pinned above ordinary windows by default; configurable independently of the main window). You can reopen it anytime from the tray menu (**Review last match**), or **Matches → Review players…**.

<details>
<summary>Show the post-game review and its settings</summary>

Select a player on either team to edit their rating, **Avoid locally** flag or note. Choose **Save player** or press **Ctrl+S**.

![Match review showing both teams and the selected player’s rating, Avoid flag and note editor](images/match-review.png)

To change when the review opens or whether it stays on top, scroll to **Settings → General → Players and matches**.

![Players and matches with automatic review and always on top enabled and experimental skill estimates off](images/settings-review-window.png)

</details>

- **Team and individual results.** The header shows the team result, its evidence source, and map standing. On a Legion TD draw, a time in the final scoreboard’s **Left At** row gives that player one **Loss** and one **Game left**, even if their result cell says **Draw**. Players who stayed keep their draw. A matching replay can also establish the departure, and the match counts once.
- **Player colors.** A swatch beside a player’s name shows the Warcraft color recorded for that game. The current roster, player HUD, match participants and post-game review all use the same colors. Older observed games can show a color when their matching replay supplies it.
- **Scoreboard ELO.** When LobbyWatch captures the final Team OZE Legion TD scoreboard, it keeps the displayed table even if Warcraft exits without saving a replay. Open **Matches → Result evidence** to read the captured names, statistics and awards. A missing ELO cell or a Win Streak row still allows a player’s result and departure to count. The rating figure and signed change are recorded as displayed. LobbyWatch reports an ending ELO when the board convention or a matching replay’s opening rating establishes it. Earlier figures are marked **(last)**. Right-click an ELO cell for its source.
- **Older replays.** **Import file…** adds one saved game from any folder. **Scan replays** reads the newest files in your saved folder, 50 by default and up to 500. A replay can create a match even if LobbyWatch was closed or you installed it later. Copies with the same replay content update one match. Rescanning cannot recreate a missed scoreboard or an overwritten final save.
- **Overall W/L** shows that player’s personal record. In Advanced mode, **Your W/L with** and **Your W/L vs.** show your own wins and losses when you played on the same team and on opposite teams. Each player’s early departures count separately.
- **Personal ratings vs experimental local skill:** Set your **1–5 rating**, **Avoid / ban list (local)** flag (a private reminder only—never an automatic kick or report), and note, then press **Ctrl+S** to save them. LobbyWatch’s calculated local skill estimate is **experimental and off by default**; enable **Settings → General → Show local skill estimates (experimental)** to display it alongside your ratings. It is always kept separate from game-reported ELO.

---

### Older replay recovery

**Online recovery requires confirmation each time.** The public download includes the service hostname `mapward-decoder.gevogk.workers.dev` in `decoder-host.txt` beside `LobbyWatch.exe`. Check the destination shown before sending any data. Removing this file and restarting disables recovery. Local import works offline.

**Recovery is manual.** In **Matches**, select a participant to see **ELO evidence** under **Result evidence**. The newest eligible observation supplies Last ELO. An unconfirmed board showing 2024 (+2) supplies 2024. An opening of 2024 confirms a resulting 2026, while an opening of 2022 confirms 2024. The signed change alone cannot settle the ending. Ignored games, interrupted recordings, cheat maps and games held for map review cannot replace an earlier eligible reading.

**Import file…** reads a saved replay locally. Use it for moved or renamed files. Open **Matches → Replay options → Legion stats…** to preview missing starting stats.

- **Preview this player in this game** checks the participant in the selector.
- **Preview this game** checks outstanding participants in the selected match.
- **Choose multiple replays…** imports up to 64 selected replay files locally before asking about online recovery.
- **Preview all missing stats in history** includes older recorded games outside the current filter. Set the replay folder in **Replay options** first.

<details>
<summary>Show the four Legion stats preview options</summary>

![Legion TD stats showing the service address and separate previews for one player, one game, multiple replays or saved history](images/legion-recovery.png)

</details>

Review the number of games and player records, destination and data categories. Confirm only the operation you want. Each retry checks only missing eligible records. Cancel stops the batch and keeps previous successes and local imports. After a busy response, wait for the indicated retry delay. Open **import issues** to see individual problems.

The service returns starting ELO, games played, wins and early departures. **Result evidence** shows the available starting values. These counters describe games before this replay. They cannot by themselves establish who won, who left, a final ELO or an ELO change. Comparing consecutive, compatible records can support an earlier result. If a version is unsupported or a startup pair is missing, ordinary local import still works for readable files.

**Privacy.** Confirm once for the previewed operation. LobbyWatch groups whole games into requests of up to 24 player records each. The service receives information derived from usernames, sync codes and game counts. These can identify players. The service also sees your IP address. Full BattleTags, replay files, chat and personal notes stay on this PC.

**Command line.** Run this from the package folder to preview a request. Type `SEND` to confirm. Omit `--player 'Example#1234'` for all outstanding participants.

```powershell
$history = Join-Path $env:LOCALAPPDATA 'LobbyWatch\match-history.json'
.\runtime\LobbyWatch.Cli.exe --recover-legion $history --player 'Example#1234' '.\old-match.w3g'
```

Replace the example replay path with yours. You can list up to 64 files or use a new JSON history path to try recovery separately. A package without a configured service reports that recovery is unavailable before sending any data.

Open **Matches** to see the recovered counters when you use the app's history file. If LobbyWatch was already running, restarting it loads the updated history.

LobbyWatch checks the replay format, player identities and startup timing locally. Successful recovery is recorded against replay content and decoder version. Repeating the command reuses the local result.

## App and definition updates

Open **Settings → Updates** in either mode. The page shows the installed version, the latest eligible release, signed map revision and last successful checks.

When an app update is available, a banner appears above the workspace in both Simple and Advanced modes. Choose **View update** to read the release notes before downloading, or **Later** to hide the reminder for that version for 24 hours. The banner hides while a match is loading or in progress and returns afterward if the reminder is still due. You can also open **Updates** from the tray menu.

<details>
<summary>Show Settings → Updates</summary>

Choose a release channel and schedule at the top. **Check definitions** is in the lower section. This preview has online checks disabled.

![Updates tab with Stable and Daily selected, the restart switch and separate controls for signed map definitions](images/settings-updates.png)

</details>

**Compare defaults** in Settings shows how your choices differ from a new profile. It includes unsaved edits, subscription settings and counts of saved layout preferences. It hides custom paths and feed addresses. Close the comparison to keep editing.

**App checks** run when due, including at startup, with a one-hour retry after a failure. The default interval is 24 hours. Choose **Manual** or a preset from 6 hours to 7 days under **Settings → Updates**. A recent successful check carries over when you restart. This contacts GitHub even when game monitoring is paused. You can turn off scheduled checks and still use **Check now**. **Stable** is the default. **Stable and release candidates** includes previews and final versions. Apply changes to the channel before checking. Switching channels cannot downgrade the app.

1. Read the release notes. **Remind me later** hides the notice for 24 hours. **Skip version** hides it for that version. Both leave manual installation available.
2. Close Warcraft III. Choose **Download and install…** and confirm. You can close Settings during the download. Return to **Settings → Updates** to check progress or choose **Cancel update**.
3. Once LobbyWatch verifies the download, choose **Update and restart**. If you turned off the restart option, the button says **Update and exit**. Apply any pending settings changes first.
4. To install later, keep using LobbyWatch. A normal exit installs the verified update and leaves the app closed. If closing the window sends it to the tray, choose **Exit** from the tray menu. Exiting during a download discards the incomplete file. If Warcraft III may still be running when you exit, LobbyWatch cancels installation.

Keep using your original shortcut. The original folder must be writable and have room for the new copy in `LobbyWatch.updates`. Leave that folder and its contents together. Portable configuration files stay next to the original executable.

**Remove unused versions…** checks old installations against their signed package records before removing them. Close Warcraft III first. Current, rollback and backup versions stay in place. Older folders without a receipt and folders with extra or modified files are skipped.

**Roll back…** prepares the previous version. Choose **Roll back and restart** or **Roll back and exit**, depending on your restart setting. You can also wait until your next normal exit. If a trial version fails to show its main window, use the original shortcut again to return to the previous version. Rollback leaves settings and history in place. An older app may not understand newer history formats. Back up your data before an upgrade if you may need to go back.

To upgrade manually, exit LobbyWatch from the tray menu, back up `%LOCALAPPDATA%\LobbyWatch` with the app closed and [extract the new ZIP](#install-and-verify-the-download) into a fresh folder.

**Check definitions** refreshes only the signed map catalog. Enabled definitions update every 30 minutes by default while monitoring and take effect immediately. For a failed check, the last verified catalog stays active. If a new format requires a newer app, upgrade first. [Catalog updates](#catalog-updates) controls feed addresses and subscriptions. **Maps → Offer map updates on startup** concerns the Warcraft map files themselves.

---

## Troubleshooting and data storage

| Symptom | What to check |
| --- | --- |
| **Waiting for game state** | Open Custom Games or a lobby in Warcraft III. In Advanced mode, check **Game status** for connection details. |
| **I’m in Custom Games** button is shown | Manual connection confirmation is turned on in **Settings → Monitoring**. Click it only while Warcraft is at Custom Games or inside a lobby. |
| **Waiting for lobby details** | You just entered a lobby and Warcraft has not sent the roster yet. LobbyWatch waits a few seconds so it does not check an unrelated local file by name. |
| **Waiting for local map** | Verify your map folder under **Settings → Maps → Choose map folder…** and wait for the download to finish. |
| **Unsupported game build** | Live lobby following requires Warcraft III `3.0.1.24371`. Folder checks, **Local maps** and replay imports still work. |
| **Access denied to game handles** | An optional elevation prompt appears only if the open-handle helper receives an access failure. |
| **Settings could not be loaded** | Monitoring starts paused and the unreadable file is preserved. Review and save Settings (a `.bak` backup is retained). |
| **Notes or ratings cannot be read** | LobbyWatch never silently resets personal data. Keep the reported file and its `.bak` backup before troubleshooting. |

### Shutdown diagnostics

Open **Advanced mode → Debug → Game status**. **Last Warcraft exit** shows the last time LobbyWatch observed Warcraft disappear and the socket close result. Choose **Exit details…** to see local timestamps for events up to one minute before that check and ten seconds after it. A new game leaves the previous exit available. **Copy as text** copies the report without chat or account data. You can leave **Full bodies** off. Clearing the message buffer leaves this report intact.

If no exit is recorded, keep monitoring on until Warcraft closes. A disconnected socket alone does not establish that Warcraft exited. If Warcraft freezes, note the time so you can compare it with the timeline.

The local file `%LOCALAPPDATA%\LobbyWatch\shutdown.log` records UTC timestamps for game detection and exit, overlay tracking stopping, and socket events. `Socket.CloseAcknowledged` means LobbyWatch replied to the game's close request. `Socket.ReconnectDeferred` follows a going-away signal. `Socket.Aborted` can also occur during ordinary cancellation. `Game.ExitObserved` is the first poll that finds the game gone. The log cannot identify a keypress or prove why a hang happened. It keeps one previous file at about 64 KiB and contains no player names, session tokens or game messages.

### Where your data lives

Your profile is stored under `%LOCALAPPDATA%\LobbyWatch` (settings, SQLite catalog, player notes, ratings, and match history). **Exit LobbyWatch completely** before backing up or restoring this folder so SQLite sidecar files (`-wal`, `-shm`) stay consistent. Never delete `%LOCALAPPDATA%\LobbyWatch` when upgrading to a new release folder.
