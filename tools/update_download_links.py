"""Point the README and installation guide at one stable Windows release."""
import argparse
import json
from pathlib import Path
import re
import sys


DOWNLOAD = 'https://github.com/g3v0/LobbyWatch/releases/download'
STABLE_TAG = r'v[0-9]+\.[0-9]+\.[0-9]+'
ZIP_NAME = rf'LobbyWatch-{STABLE_TAG}-win-x64\.zip'
ZIP_LINK = rf'{re.escape(DOWNLOAD)}/{STABLE_TAG}/{ZIP_NAME}'


def published_tag(release):
    tag = release['tag_name']
    if release['draft'] or release['prerelease'] or not re.fullmatch(STABLE_TAG, tag):
        raise ValueError('Expected a published stable release')
    archive = f'LobbyWatch-{tag}-win-x64.zip'
    uploaded = {asset['name'] for asset in release['assets'] if asset['state'] == 'uploaded'}
    if not {archive, archive + '.sha256'} <= uploaded:
        raise ValueError(f'Missing Windows ZIP or checksum for {tag}')
    return tag


def replace_once(text, pattern, value, path):
    result, count = re.subn(pattern, lambda _: value, text)
    if count != 1:
        raise ValueError(f'Expected one match in {path}, found {count} for {pattern}')
    return result


def update_links(root, tag):
    if not re.fullmatch(STABLE_TAG, tag):
        raise ValueError('Expected a stable version tag')
    archive = f'LobbyWatch-{tag}-win-x64.zip'
    url = f'{DOWNLOAD}/{tag}/{archive}'
    guide = root / 'docs/USER_GUIDE.md'
    changes = {}
    for path in (root / 'README.md', guide):
        original = path.read_bytes().decode('utf-8')
        text = replace_once(original, rf'(?<=\]\(){ZIP_LINK}(?=\))', url, path)
        if path == guide:
            text = replace_once(text, rf'(?<=\]\(){ZIP_LINK}\.sha256(?=\))', url + '.sha256', path)
            text = replace_once(text, rf'(?<=Get-FileHash \.\\){ZIP_NAME}(?= -Algorithm SHA256)', archive, path)
        if text != original:
            changes[path] = text
    # Validate both documents before writing either. Preserve the original line endings.
    for path, text in changes.items():
        path.write_bytes(text.encode('utf-8'))
    print(f'{tag} Windows download links: {len(changes)} documents updated')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--package-tag', help='For the bundled docs only. Otherwise read the latest release JSON from stdin.')
    args = parser.parse_args()
    update_links(Path(__file__).resolve().parents[1], args.package_tag or published_tag(json.load(sys.stdin)))
