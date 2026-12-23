"""Run only fixture-based monitor suites; never invoke the game-observation commands."""
import argparse
import hashlib
import json
import os
import pathlib
import re
import subprocess
from datetime import datetime, timezone
from run_approval import approved_run

SUITES = ('map-history-view', 'settings', 'lobby-player', 'player-notes', 'companion-review', 'companion-transition', 'replay', 'rating-history', 'match-history', 'map-activity', 'map-discovery', 'badge', 'selection', 'selection-integration', 'lobby-visit', 'map-identity', 'mpq', 'app-model', 'native-session', 'native-listing', 'listing-lifetime', 'observer', 'hash-scheduling',
          'listing-verification', 'local-api', 'menu', 'reputation', 'presentation', 'source',
          'browser-discovery', 'historical-evidence', 'updates', 'core')
BINARIES = ('Tests.exe', 'Tests.dll', 'Core.dll', 'Wc3.SimpleApi.dll', 'Wc3.Mpq.dll')


def binary_hashes(directory):
    return {name: hashlib.sha256((directory / name).read_bytes()).hexdigest() for name in BINARIES}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('test_directory', type=pathlib.Path, help='directory containing Tests.exe and its libraries')
    parser.add_argument('output_directory', type=pathlib.Path, help='new directory for suite logs and the JSON receipt')
    # Restricted sandboxes can block a suite from inspecting a child process it
    # starts for itself. Naming it here records it as skipped so later suites still run.
    parser.add_argument('--skip', action='append', default=[], choices=SUITES, metavar='SUITE',
                        help='do not run this suite; recorded as skipped (repeatable)')
    parser.add_argument('--suite', action='append', choices=SUITES, metavar='SUITE',
                        help='run a focused set of suites (repeatable; default is all)')
    args = parser.parse_args()
    suites = [s for s in SUITES if not args.suite or s in args.suite]
    steps = [s if s not in args.skip else f'skip {s}' for s in suites]
    with approved_run(f'Offline checks in {args.test_directory}', steps, allow_hosted=True) as step:
        run_suites(parser, args, suites, step)


def run_suites(parser, args, suites, step):
    test_directory = args.test_directory.resolve()
    executable = test_directory / 'Tests.exe'
    output = args.output_directory.resolve()
    logs = output / 'offline-test-logs'
    receipt_path = output / 'offline-test-results.json'
    if receipt_path.exists() or receipt_path.is_symlink():
        parser.error(f'Use a new output directory: {receipt_path} already exists')
    # Claim the logs directory before launching anything, even when another runner
    # has just started and has not written its first log yet.
    try:
        logs.mkdir(parents=True)
    except FileExistsError:
        parser.error(f'Use a new output directory: {logs} already exists')
    identities = binary_hashes(test_directory)
    results = []
    flags = subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS if os.name == 'nt' else 0
    for index, suite in enumerate(suites, 1):
        step(index)
        if suite in args.skip:
            step.finish("Skipped")
            print(f'{suite}: SKIPPED (--skip)', flush=True)
            results.append(dict(suite=suite, exitCode=None, checks=0, summary='skipped by --skip'))
            continue
        command = [str(executable)] + ([] if suite == 'core' else ['--' + suite + '-tests'])
        completed = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                   creationflags=flags, timeout=90)
        log = completed.stdout.decode('utf-8', errors='replace')
        (logs / (suite + '.txt')).write_text(log, encoding='utf-8')
        lines = log.strip().splitlines()
        summary = lines[-1] if lines else '(no output)'
        match = re.match(r'^(\d+) .*checks passed|^(\d+) checks passed', summary)
        count = int(next(group for group in match.groups() if group)) if match else 0
        print(f'{suite}: {summary}', flush=True)
        results.append(dict(suite=suite, exitCode=completed.returncode, checks=count, summary=summary))
        if completed.returncode or not count:
            raise SystemExit(f'Failed suite: {suite}; see {logs / (suite + ".txt")}')
        current = binary_hashes(test_directory)
        if current != identities:
            changed = ', '.join(name for name in identities if current[name] != identities[name])
            raise SystemExit(f'Test binaries changed during {suite}: {changed}; see {logs}')
        step.finish("Passed", count)
    receipt = dict(completedUtc=datetime.now(timezone.utc).isoformat(),
                   gameAccess='None: fixtures and test-owned processes only',
                   binaries=identities, requestedSuites=suites, results=results, totalChecks=sum(r['checks'] for r in results),
                   skipped=[r['suite'] for r in results if r['checks'] == 0])
    with receipt_path.open('x', encoding='utf-8') as file:
        file.write(json.dumps(receipt, indent=2) + '\n')

if __name__ == '__main__':
    main()
