"""Capture LobbyWatch's real windows as PNGs, for looking at the UI after a change.

The smoke fixtures draw hidden forms into bitmaps, which is not what Windows
paints on screen. This runs the isolated preview shell, shows each page for a
moment and saves the composited window. It never connects to Warcraft.

By default the pages show built-in fixture data. Pass --state to use a copy of
a profile folder with permission. Keep those images private. The
files are copied to a temporary folder first and the source is not modified.
The windows open on a separate hidden desktop, so nothing appears on screen and
the capture is the same as it would be there. --visible uses the real desktop.
"""
import argparse
import json
from pathlib import Path, PureWindowsPath

import hidden_desktop
from run_approval import approved_run


def captured_images(receipt, exit_code):
    result = json.loads(receipt.read_text(encoding='utf-8-sig'))
    if not isinstance(result, dict):
        raise ValueError('expected a JSON object')
    if exit_code or result.get('passed') is not True:
        raise ValueError(f'exit {exit_code}: {result.get("error") or "capture did not report a pass"}')
    names = result.get('images')
    if not isinstance(names, list) or not names:
        raise ValueError('expected a nonempty list of captured images')
    images = []
    for name in names:
        # The walkthrough records Path.GetFileName after saving each bitmap.
        if not isinstance(name, str) or PureWindowsPath(name).name != name or ':' in name:
            raise ValueError(f'expected a PNG file name: {name!r}')
        path = (receipt.parent / name).resolve()
        if path.parent != receipt.parent or Path(name).suffix.lower() != '.png' or not path.is_file():
            raise ValueError(f'expected a PNG file in the output directory: {name!r}')
        if path in images:
            raise ValueError(f'duplicate capture: {name}')
        # Check both ends so an interrupted write cannot count as a saved window.
        with path.open('rb') as image:
            if image.read(8) != b'\x89PNG\r\n\x1a\n':
                raise ValueError(f'missing PNG signature: {name}')
            if image.seek(0, 2) < 20:
                raise ValueError(f'truncated PNG: {name}')
            image.seek(-12, 2)
            if image.read(12) != b'\0\0\0\0IEND\xae\x42\x60\x82':
                raise ValueError(f'missing PNG end chunk: {name}')
        images.append(path)
    return images


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('app_directory', type=Path, help='folder containing LobbyWatch.exe')
    parser.add_argument('output_directory', type=Path, help='new folder for the PNG files')
    parser.add_argument('--state', type=Path, help='state folder to copy realistic data from')
    pages = parser.add_mutually_exclusive_group()
    pages.add_argument('--branding', action='store_true', help='capture the sidebar, setup and Windows icons only')
    pages.add_argument('--guide-options', action='store_true', help='capture setup, Check folder and Settings with sample paths for the user guide')
    pages.add_argument('--folder-cleanup', action='store_true', help='exercise the cleanup wizard using disposable maps only')
    pages.add_argument('--folder-and-matches', action='store_true', help='capture folder progress, review and match warnings using sample data')
    pages.add_argument('--lobby-overlays', action='store_true', help='exercise and capture only the Warcraft overlay fixtures')
    pages.add_argument('--hive-browser', action='store_true', help='capture the Hive window with an isolated profile and local sample downloads')
    pages.add_argument('--history-cards', action='store_true', help='capture Simple Current, History, the player editor and Advanced Details at normal and minimum size')
    pages.add_argument('--update-banner', type=Path, metavar='SIGNED_FEED',
                       help='check app reminders in both modes using a local signed windows-x64.json')
    pages.add_argument('--workspaces', action='store_true', help='capture the workspace panes at normal, minimum and detached sizes')
    pages.add_argument('--map-details', action='store_true', help='capture only Local maps and Map catalogs with sample files')
    pages.add_argument('--pane-drags', action='store_true', help='record workspace pane drags with sample data on the hidden desktop')
    pages.add_argument('--grid-drags', action='store_true',
                       help='include native Players column-divider drags in the full fixture walkthrough; these can move the pointer')
    parser.add_argument('--visible', action='store_true',
                        help='open the windows on the desktop in use instead of a hidden one; ask whoever is at the computer first')
    args = parser.parse_args()
    arguments = [args.app_directory, args.output_directory]
    if args.state:
        arguments.extend(['--state', args.state])
    if args.branding:
        if args.state or args.visible:
            parser.error('--branding requires an isolated hidden desktop and sample data')
        arguments.append('--branding')
    if args.guide_options:
        if args.state or args.visible:
            parser.error('--guide-options requires an isolated hidden desktop and sample data')
        arguments.append('--guide-options')
    if args.update_banner:
        if args.state or args.visible or not args.update_banner.is_file():
            parser.error('--update-banner requires a local signed feed and an isolated hidden desktop')
        arguments.extend(['--update-banner', str(args.update_banner.resolve())])
    if args.folder_cleanup:
        if args.state or args.visible:
            parser.error('--folder-cleanup requires an isolated hidden desktop and sample data')
        arguments.append('--folder-cleanup')
    if args.folder_and_matches:
        if args.state or args.visible:
            parser.error('--folder-and-matches requires an isolated hidden desktop and sample data')
        arguments.append('--folder-and-matches')
    if args.pane_drags:
        if args.state or args.visible:
            parser.error('--pane-drags requires an isolated hidden desktop and sample data')
        arguments.append('--pane-drags')
    if args.workspaces:
        if args.state or args.visible:
            parser.error('--workspaces requires an isolated hidden desktop and sample data')
        arguments.append('--workspaces')
    if args.map_details:
        if args.state or args.visible:
            parser.error('--map-details requires an isolated hidden desktop and sample data')
        arguments.append('--map-details')
    if args.hive_browser:
        if args.state or args.visible:
            parser.error('--hive-browser requires an isolated hidden desktop and sample data')
        arguments.append('--hive-browser')
    if args.lobby_overlays or args.history_cards:
        option = '--lobby-overlays' if args.lobby_overlays else '--history-cards'
        if args.state:
            parser.error(f'{option} uses synthetic lobbies')
        arguments.append(option)
    if args.visible:
        arguments.append('--visible')
    if args.grid_drags:
        if args.state:
            parser.error('--grid-drags requires the built-in Players fixtures')
        arguments.append('--grid-drags')
    hidden_desktop.delegate_to_windows_python(__file__, *arguments)

    app = args.app_directory.resolve() / 'LobbyWatch.exe'
    output = args.output_directory.resolve()
    receipt = output / 'result.json'
    if receipt.exists():
        parser.error(f'Use a new output directory: {receipt}')
    # Older builds always drag in --ui-capture. An unknown mode exits before opening the preview.
    mode = '--ui-capture-no-drags'
    if args.branding:
        mode = '--branding-capture'
    elif args.guide_options:
        mode = '--guide-options-capture'
    elif args.folder_cleanup:
        mode = '--folder-cleanup-capture'
    elif args.folder_and_matches:
        mode = '--folder-and-matches-capture'
    elif args.lobby_overlays:
        mode = '--lobby-overlay-capture'
    elif args.hive_browser:
        mode = '--hive-browser-capture'
    elif args.history_cards:
        mode = '--history-cards-capture'
    elif args.workspaces:
        mode = '--workspaces-capture'
    elif args.map_details:
        mode = '--map-details-capture'
    elif args.pane_drags:
        mode = '--pane-drags-capture'
    elif args.grid_drags:
        mode = '--ui-capture-with-grid-drags'
    command = [str(app), mode, str(output)]
    if args.state:
        command.append(str(args.state.resolve()))
    if args.update_banner:
        command = [str(app), '--update-banner-capture', str(output), str(args.update_banner.resolve())]
    desktop = 'VISIBLE desktop' if args.visible else 'hidden desktop'
    scope = command[1].removeprefix('--')
    if args.state:
        scope += f' using state from {args.state}'
    with approved_run(f'Capture {scope} ({desktop}) in {args.app_directory}',
                      ['capture windows', 'verify images']) as step:
        step(1)
        code = hidden_desktop.run(command, 180, args.visible)
        step(2)
        check_images(command, receipt, code)


def check_images(command, receipt, code):
    if not receipt.exists():
        if code == 2 and command[1] in ('--ui-capture-no-drags', '--ui-capture-with-grid-drags'):
            raise SystemExit('This build does not support opt-in grid drags. Rebuild LobbyWatch for a full capture.')
        raise SystemExit(f'No receipt (exit {code})')
    try:
        images = captured_images(receipt, code)
    except (ValueError, OSError, RuntimeError) as error:
        raise SystemExit(f'Capture failed; see {receipt}\n{error}') from error
    if command[1] == '--pane-drags-capture':
        print(f'{len(images)} frames captured in {receipt.parent}. Inspect the motion and frame timings.')
        return
    for path in images:
        print(path)
    print(f'{len(images)} windows captured. Look at them; a capture is not a pass.')


if __name__ == '__main__':
    main()
