"""Fetch pinned, hash-checked build and test inputs into .dependencies/.

Downloads verified development inputs for archive tests. Does not install or
execute downloaded binaries.
"""
import argparse
import hashlib
import json
import pathlib
import urllib.request
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[1]
ASSETS = {
    "mpqcli.exe": ("https://github.com/thegraydot/mpqcli/releases/download/v0.13.0/mpqcli-windows-x86_64.exe", "45cf3048ee2440a82ed0217a9f14be43aa0b55b02ad03baad246a627915f7c59"),
    "mpqcli-linux": ("https://github.com/thegraydot/mpqcli/releases/download/v0.13.0/mpqcli-linux-x86_64", "ecef6893b8eb77a8caca830d3d8d9667fedb121bc93b10a42160dbc580fdadf1"),
}


def main():
    argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    ).parse_args()
    folder = ROOT / '.dependencies'
    folder.mkdir(exist_ok=True)
    assets = ASSETS
    for name, (url, expected) in assets.items():
        target = folder / name
        if not target.exists() or hashlib.sha256(target.read_bytes()).hexdigest() != expected:
            with urllib.request.urlopen(url, timeout=60) as response:
                payload = response.read(40_000_001)
            if len(payload) > 40_000_000 or hashlib.sha256(payload).hexdigest() != expected:
                raise ValueError('Dependency hash mismatch: ' + name)
            target.write_bytes(payload)
        print(name, expected)
    (folder / 'mpqcli-linux').chmod(0o755)
    manifest = {name: {'url': url, 'sha256': sha256} for name, (url, sha256) in assets.items()}
    (folder / 'manifest.json').write_text(json.dumps(manifest, indent=2), encoding='utf-8')

if __name__ == '__main__':
    main()
