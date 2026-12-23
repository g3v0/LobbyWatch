"""Check local links in the current root and user-facing documentation."""
import argparse
from pathlib import Path
import re
from urllib.parse import unquote, urlsplit


# Inline destinations and the single-line reference definitions used by the guides.
LINK = re.compile(
    r'\]\((?P<inline>[^\s)]+)\)'
    r'|^ {0,3}\[(?!\^)[^\[\]\r\n]+\]:[ \t]*(?P<reference>[^\s<>]+)[ \t]*$',
    re.MULTILINE,
)


def missing_links(root):
    root = Path(root).resolve()
    failures = []
    documents = [*root.glob('*.md'), *(root / 'docs').glob('*.md')]
    for document in sorted(documents):
        for link in LINK.finditer(document.read_text(encoding='utf-8')):
            target = link.group('inline') or link.group('reference')
            parsed = urlsplit(target)
            if parsed.scheme or parsed.netloc or not parsed.path:
                continue
            destination = (document.parent / unquote(parsed.path)).resolve()
            if not destination.is_relative_to(root) or not destination.exists():
                failures.append(f'{document.relative_to(root)}: {target}')
    return failures


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('root', nargs='?', type=Path, default=Path(__file__).resolve().parents[1])
    args = parser.parse_args()
    failures = missing_links(args.root)
    if failures:
        parser.exit(1, 'Broken local documentation links:\n' + '\n'.join(failures) + '\n')
    print('Current documentation links passed.')


if __name__ == '__main__':
    main()
