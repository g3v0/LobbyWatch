# Changelog

## 1.13.18

- Show app updates above the workspace in Simple and Advanced modes. **View update** opens the release notes. **Later** hides the reminder for that version for 24 hours. The banner stays hidden while a match loads or is in progress.

## 1.13.17

- Space GitHub update checks at least 100 ms apart. If GitHub returns HTTP 503, retry once after 1.5 seconds or wait longer when GitHub asks. The default signed map feed uses its alternate download route for that retry.

## 1.13.16

- Retry the default signed map definitions download once through GitHub’s Contents API when the raw file host returns a temporary HTTP error, including 503. Both downloads use the same signature and revision checks. If both fail, LobbyWatch keeps the last verified definitions.
- Add **Update and restart** to **Settings → Updates** once an app download is verified. With restart disabled, the button reads **Update and exit**. A normal exit installs a ready update and leaves LobbyWatch closed. Rollback offers the same choice.

## 1.13.14

- Give History and Details more room by reducing the margins around the Map monitor and tightening the History list in both modes.
- Use a softer blue for reviewed unofficial variants in the app and Warcraft overlays. Unknown, pending and unverified maps stay gray.
- Explain filled and outlined icons next to the Custom Games screenshot in the README.

## 1.13.13

- Let short Alt+Tab transitions through several windows finish without pausing the lobby icons. Repeated focus switching still triggers the safety delay.
- Show reviewed unofficial variants in blue. Gray marks unknown, pending and unverified maps. A gray up arrow marks a newer, unconfirmed version.

## 1.13.12

- Restart Custom Games and lobby icons when you Alt+Tab back to Warcraft, without waiting for the next dashboard refresh. Local overlay timings now show focus changes and pauses caused by rapid switching.

## 1.13.11

- Keep the Custom Games icon column visible when Warcraft briefly rebuilds a long list after scrolling or during a refresh. Joining a lobby or leaving the list still clears the icons when Warcraft reports the screen change.

## 1.13.10

- Move Custom Games icons together during small scrolls and avoid redrawing unchanged icons. Quickly scrolling back to the same listing can reuse its still-current map evidence.
- Record local timings for list refreshes, lobby joins, player icons and map checks to help diagnose flicker and slow joins.

## 1.13.9

- Keep the Custom Games icon column visible through brief list redraws. The icons still clear as soon as LobbyWatch detects that you joined a lobby or left the list.

## 1.13.8

- Hide the Custom Games icons and host tooltip promptly when you join a lobby or go back. Keep icons steady during a brief list refresh.
- Find setup steps in the README and a keyboard shortcut table, update instructions and Warcraft exit diagnostics in the user guide.

## 1.13.7

- Preview map labels and accent colors together in Settings. Edits made while an earlier save finishes stay marked as unsaved.
- Clear a player search from the HUD and spot keyboard shortcuts more easily in the tips.
- Keep the **Local maps** heading visible at minimum size and find map catalog actions below the details. Hive downloads show progress even when the file size is unknown.
- Reduce repeated work when refreshing an unchanged roster or drawing colored map names. Text measurements refresh when you move a window between displays with different scaling.

## 1.13.6

- Use **Alt+Left** and **Alt+Right** to move between folder check results without losing checked files.
- In Simple mode, **Current** shows a single way to resume monitoring and hides the folder shortcut while Warcraft III is running.
- Scroll to the end of map details in a small **Local maps** window. **Reload saved notes** stays available in **Players** even when match history is unavailable.
- See illustrated setup, settings and cleanup examples in the user guide and a Custom Games icon legend in the README.

## 1.13.5

- See whether monitoring is active in Simple mode's History view.
- Start or cancel a folder check below the folder path. Canceling a re-check brings back your previous results and cleanup progress.
- Find replay controls below the Matches list. The default columns adjust to keep the host visible as you resize the window.

## 1.13.4

- Start a folder check directly below the folder path. Review grouped findings and follow guided cleanup one step at a time.
- See your own host ratings and note icons in Custom Games. Hover to read a saved note.
- Recognize Tower Survivors 2x variants without mistaking the multiplier for a newer release number.
- See examples of lobby map warnings, player records and notes in the README.

## 1.13.3

- Automatic host warnings are off by default. A blue host icon marks a saved note or rating, and a slash marks Avoid.
- Under Settings → In game → Advanced host warnings, opt in to experimental warnings and adjust the minimum sessions, overall percentage and recent count.

## 1.13.2

- Start folder checks and finish guided cleanup from the bottom action bar.
- Keep an enlarged Simple window in place when switching to Advanced, growing only where needed to fit the controls.
- Give map details more room by trimming the space around the History details panel.

## 1.13.1

- Check a folder from Simple or Advanced mode, follow scan progress and open grouped results or guided cleanup.
- Find newer installed-map releases after a beta and avoid restoring outdated versions during cleanup. Older DBZ Tribute Reforged development builds no longer block release checks.
- Distinguish earlier Legion versions and separate editions, and optionally ignore spaces when sorting Local maps.
- See why a match was excluded. Post-game review shows your own record with and against each player alongside their overall record.
- Preview missing Legion stats across multiple replays or saved history before confirming online recovery.

## 1.13.0

Initial Windows x64 preview.

- Compare a lobby's advertised map with local files and publisher records. Check a specific copy before hosting.
- Review a map folder for known cheats, duplicate files, modified releases and missing maps.
- Keep private player notes and ratings, and open the in-game player HUD with **Ctrl+Shift+G**.
- Review matches without replay autosave. Supported Legion TD scoreboards and optional replay imports add details.
- Receive signed map definitions automatically while monitoring and choose when to install app updates.

[Installation, compatibility and upgrades](docs/RELEASE_NOTES.md)
