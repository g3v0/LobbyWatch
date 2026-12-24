"""Run fixture-only Windows UI checks; none connects to Warcraft or the user's profile."""
import argparse
import json
from pathlib import Path
import time

import hidden_desktop
from run_approval import approved_run

SUITES = ('postgame', 'workspace', 'settings-theme', 'lobbywatch', 'match-history', 'help', 'review', 'selection-layout', 'badge-layout', 'activity-layout',
          'players', 'discovery', 'presentation', 'hash-workflow', 'stability')


def passed_checks(receipt, exit_code):
    if not receipt.is_file():
        raise ValueError(f'no receipt (exit {exit_code})')
    try:
        result = json.loads(receipt.read_text(encoding='utf-8-sig'))
    except RecursionError as error:
        raise ValueError('receipt JSON is nested too deeply') from error
    if not isinstance(result, dict):
        raise ValueError('expected a JSON object in the receipt')
    if exit_code or result.get('passed') is not True:
        reasons = [f'exit {exit_code}'] if exit_code else []
        error = result.get('error')
        if isinstance(error, str) and error.strip():
            reasons.append(error.strip().splitlines()[0])
        scenarios = result.get('scenarios')
        if isinstance(scenarios, list):
            for scenario in scenarios:
                if isinstance(scenario, dict) and scenario.get('stable') is False:
                    name = scenario.get('scenario')
                    if isinstance(name, str) and name:
                        reasons.append(name)
        raise ValueError('; '.join(reasons) or 'receipt did not report a pass')
    checks = result.get('checks')
    count = len(checks) if isinstance(checks, list) else checks
    if type(count) is not int or count <= 0:
        raise ValueError('no checks recorded')
    return count


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('app_directory', type=Path, help='directory containing LobbyWatch.exe')
    parser.add_argument('output_directory', type=Path, help='new directory for suite receipts and summary JSON')
    parser.add_argument('--visible', action='store_true',
                        help='open the windows on the desktop in use instead of a hidden one; ask whoever is at the computer first')
    choices = (*SUITES, 'perf-benchmark')
    parser.add_argument('--suite', action='append', choices=choices,
                        help='run a named suite during development (repeatable). Omit for the full release run')
    args = parser.parse_args()
    suites = [name for name in choices if (not args.suite and name in SUITES) or (args.suite and name in args.suite)]
    arguments = [args.app_directory, args.output_directory]
    for name in args.suite or ():
        arguments.extend(['--suite', name])
    if args.visible:
        arguments.append('--visible')
    hidden_desktop.delegate_to_windows_python(__file__, *arguments)

    desktop = 'VISIBLE desktop' if args.visible else 'hidden desktop'
    with approved_run(f'UI checks ({desktop}) in {args.app_directory}', suites) as step:
        run_suites(args, suites, step)


def run_suites(args, suites, step):
    app = args.app_directory.resolve() / 'LobbyWatch.exe'
    root = args.output_directory.resolve()
    results, failures = [], []
    # Every suite runs even after a failure so one broken fixture never hides
    # regressions in the suites that follow it.
    seconds = {}
    for index, suite in enumerate(suites, 1):
        step(index)
        folder = root / suite
        folder.mkdir(parents=True, exist_ok=True)
        receipt = folder / 'result.json'
        if receipt.exists():
            parser.error(f'Use a new output directory: {receipt}')
        start = time.perf_counter()
        try:
            # Hidden windows still share the user's hardware and can cause stutters.
            # Stability also observes sixty real one-second ticks in the open HUD.
            timeout = 390 if suite == 'stability' else 300
            command = [str(app), '--' + suite + '-smoke', str(receipt)]
            options = {}
            code = hidden_desktop.run(command, timeout, args.visible, **options)
            count = passed_checks(receipt, code)
        except TimeoutError:
            step.finish("Failed")
            failures.append(f'{suite}: timed out')
            print(f'{suite}: FAILED (timed out)', flush=True)
            continue
        except (OSError, ValueError) as error:
            step.finish("Failed")
            failures.append(f'{suite}: {error}; see {receipt}')
            print(f'{suite}: FAILED ({error})', flush=True)
            continue
        finally:
            seconds[suite] = round(time.perf_counter() - start, 3)
        step.finish("Passed", count)
        results.append(dict(suite=suite, checks=count))
        print(f'{suite}: {count} checks passed ({seconds[suite]:.1f}s)', flush=True)
    (root / 'ui-results.json').write_text(json.dumps(dict(results=results, failures=failures,
        requestedSuites=suites, fullRun=set(SUITES).issubset(suites), seconds=seconds,
        totalChecks=sum(item['checks'] for item in results), gameAccess=False), indent=2) + '\n', encoding='utf-8')
    if failures:
        raise SystemExit(f'{len(failures)} of {len(suites)} suites failed:\n' + '\n'.join(failures))


if __name__ == '__main__':
    main()
