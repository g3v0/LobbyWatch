"""Check runner accounting with synthetic suite receipts and no application process."""
import base64
from contextlib import nullcontext
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import capture_ui as capture
import hidden_desktop
import run_approval
import run_offline_tests as offline
import run_ui_checks as ui


def offline_build(folder):
    for name in ('Tests.exe', 'Tests.dll', 'Core.dll', 'Wc3.SimpleApi.dll', 'Wc3.Mpq.dll'):
        (folder / name).write_bytes(name.encode())


class ApprovalTests(unittest.TestCase):
    def test_progress_keeps_failures_skips_and_manual_review_separate(self):
        with patch.dict(run_approval.os.environ, {'LOBBYWATCH_PROGRESS_STAGE': 'captures'}), \
             patch.object(run_approval.Progress, 'save'):
            status = run_approval.Progress(['first', 'second', 'third'])
            status.start(1)
            self.assertEqual([r['state'] for r in status.rows], ['Running', 'Pending', 'Pending', 'Pending'])
            status.finish('Passed', 8)
            status.start(2)
            status.finish('Skipped')
            status.start(3)
            status.finish('Failed')
            self.assertEqual(status.rows[0]['count'], 8)
            self.assertEqual([r['state'] for r in status.rows], ['Passed', 'Skipped', 'Failed', 'Pending'])

    def test_no_launch_without_explicit_local_approval(self):
        for runner in (ui, capture, offline):
            with self.subTest(runner=runner.__name__), tempfile.TemporaryDirectory() as folder:
                output = Path(folder) / 'results'
                with patch.dict(run_approval.os.environ, {'RUNNER_ENVIRONMENT': 'self-hosted'}), \
                     patch.object(sys, 'argv', ['runner', folder, str(output)]), \
                     patch.object(sys, 'stdin', io.StringIO('RUN\n')), \
                     patch.object(hidden_desktop, 'available', return_value=True), \
                     patch.object(hidden_desktop, 'run') as ui_launch, \
                     patch.object(subprocess, 'run') as launch:
                    with self.assertRaisesRegex(SystemExit, 'interactive terminal'):
                        runner.main()
                    launch.assert_not_called()
                    ui_launch.assert_not_called()
                    self.assertFalse(output.exists())

    def test_one_approval_and_numbered_progress(self):
        with patch.object(sys, 'stdin', io.StringIO('RUN\n\n')) as answers, \
             patch.object(sys, 'stderr', io.StringIO()) as output, \
             patch.object(answers, 'isatty', return_value=True), \
             patch.object(output, 'isatty', return_value=True), \
             patch.object(run_approval, 'exclusive_run', return_value=nullcontext()):
            with run_approval.approved_run('Sample', ['first', 'second']) as step:
                step(1)
                step(2)
            self.assertIn('[1/2] Sample | first', output.getvalue())
            self.assertIn('[2/2] Sample | second', output.getvalue())
            with self.assertRaisesRegex(SystemExit, 'Cancelled'):
                with run_approval.approved_run('Retry', ['first']):
                    self.fail('Approval was reused')


class RunnerReceiptTests(unittest.TestCase):
    def setUp(self):
        # These tests substitute in-memory receipts for the application.
        self.enterContext(patch.object(run_approval, 'confirm'))
        self.enterContext(patch.object(run_approval, 'exclusive_run', return_value=nullcontext()))

    def test_offline_receipt_records_historical_checks_and_explicit_skip(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            offline_build(root)
            output = root / 'results'
            output.mkdir()
            unrelated = output / 'build.txt'
            unrelated.write_bytes(b'build report')
            reports = [subprocess.CompletedProcess([], 0, line) for line in
                       (b'4 historical evidence checks passed', b'3 checks passed.')]
            with patch.object(offline, 'SUITES', ('historical-evidence', 'local-api', 'core')), \
                 patch.object(sys, 'argv', ['runner', str(root), str(output), '--skip', 'local-api']), \
                 patch.object(offline.subprocess, 'run', side_effect=reports):
                offline.main()
            receipt = json.loads((output / 'offline-test-results.json').read_bytes())
            self.assertCountEqual(receipt['skipped'], ['local-api'])
            self.assertEqual(receipt['totalChecks'], 7)
            self.assertIn('historical evidence', receipt['results'][0]['summary'])
            self.assertEqual(unrelated.read_bytes(), b'build report')
            self.assertEqual(receipt['binaries']['Tests.exe'], hashlib.sha256(b'Tests.exe').hexdigest())

    def test_offline_run_preserves_prior_evidence_before_launch(self):
        for old_logs, old_receipt in ((True, True), (True, False), (False, True)):
            with self.subTest(logs=old_logs, receipt=old_receipt), tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                offline_build(root)
                logs = root / 'offline-test-logs'
                receipt = root / 'offline-test-results.json'
                if old_logs:
                    logs.mkdir()
                    (logs / 'core.txt').write_bytes(b'previous log')
                if old_receipt:
                    receipt.write_bytes(b'{"totalChecks": 7}')
                with patch.object(offline, 'SUITES', ('core',)), \
                     patch.object(sys, 'argv', ['runner', folder, folder]), \
                     patch.object(offline.subprocess, 'run', return_value=subprocess.CompletedProcess([], 1, b'failed')) as run:
                    with self.assertRaises(SystemExit):
                        offline.main()
                    run.assert_not_called()
                if old_logs:
                    self.assertEqual((logs / 'core.txt').read_bytes(), b'previous log')
                else:
                    self.assertFalse(logs.exists())
                if old_receipt:
                    self.assertEqual(receipt.read_bytes(), b'{"totalChecks": 7}')

    def test_offline_run_rejects_binaries_replaced_between_suites(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            offline_build(root)
            output = root / 'results'

            def rebuild(command, **kwargs):
                core = root / 'Core.dll'
                core.write_bytes(b'new build' if '--settings-tests' in command else b'Core.dll')
                return subprocess.CompletedProcess(command, 0, b'3 checks passed.')

            with patch.object(offline, 'SUITES', ('settings', 'core')), \
                 patch.object(sys, 'argv', ['runner', folder, str(output)]), \
                 patch.object(offline.subprocess, 'run', side_effect=rebuild) as run:
                with self.assertRaisesRegex(SystemExit, r'Core\.dll'):
                    offline.main()
                self.assertEqual(run.call_count, 1)
            self.assertEqual((output / 'offline-test-logs/settings.txt').read_bytes(), b'3 checks passed.')
            self.assertFalse((output / 'offline-test-results.json').exists())

    def test_failed_offline_suite_keeps_its_log_and_stops_before_the_next(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            offline_build(root)
            output = root / 'results'
            error = subprocess.CompletedProcess([], 2, b'fixture assertion failed')
            with patch.object(offline, 'SUITES', ('settings', 'core')), \
                 patch.object(sys, 'argv', ['runner', folder, str(output)]), \
                 patch.object(offline.subprocess, 'run', return_value=error) as run:
                with self.assertRaisesRegex(SystemExit, 'Failed suite: settings'):
                    offline.main()
                run.assert_called_once()
            self.assertEqual((output / 'offline-test-logs/settings.txt').read_bytes(), error.stdout)
            self.assertFalse((output / 'offline-test-logs/core.txt').exists())
            self.assertFalse((output / 'offline-test-results.json').exists())

    def test_focused_ui_run_is_distinct_from_a_full_run(self):
        def one_suite(command, timeout, visible):
            self.assertEqual(command[1], '--lobbywatch-smoke')
            self.assertFalse(visible)
            Path(command[-1]).write_text('{"passed": true, "checks": 3}', encoding='utf-8')
            return 0

        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder) / 'results'
            with patch.object(sys, 'argv', ['runner', folder, str(output), '--suite', 'lobbywatch', '--suite', 'lobbywatch']), \
                 patch.object(hidden_desktop, 'available', return_value=True), \
                 patch.object(ui.hidden_desktop, 'run', side_effect=one_suite) as launch:
                ui.main()
                launch.assert_called_once()
            summary = json.loads((output / 'ui-results.json').read_bytes())
            self.assertFalse(summary['fullRun'])
            self.assertEqual(summary['requestedSuites'], ['lobbywatch'])
            self.assertEqual(summary['totalChecks'], 3)
            self.assertGreaterEqual(summary['seconds']['lobbywatch'], 0)

    def test_ui_runner_rejects_an_empty_passing_suite(self):
        def empty_suite(command, timeout, visible):
            Path(command[-1]).write_text('{"passed": true, "checks": []}', encoding='utf-8')
            return 0

        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            output = root / 'results'
            with patch.object(ui, 'SUITES', ('workspace',)), \
                 patch.object(sys, 'argv', ['runner', str(root), str(output)]), \
                 patch.object(hidden_desktop, 'available', return_value=True), \
                 patch.object(ui.hidden_desktop, 'run', side_effect=empty_suite):
                with self.assertRaisesRegex(SystemExit, 'no checks'):
                    ui.main()
            receipt = json.loads((output / 'ui-results.json').read_bytes())
            self.assertEqual(receipt['results'], [])
            self.assertEqual(len(receipt['failures']), 1)

    def test_optional_benchmark_does_not_replace_a_required_ui_suite(self):
        def benchmark(command, timeout, visible):
            Path(command[-1]).write_text('{"passed": true, "checks": 1}', encoding='utf-8')
            return 0

        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder) / 'results'
            with patch.object(ui, 'SUITES', ('workspace',)), \
                 patch.object(sys, 'argv', ['runner', folder, str(output), '--suite', 'perf-benchmark']), \
                 patch.object(hidden_desktop, 'available', return_value=True), \
                 patch.object(ui.hidden_desktop, 'run', side_effect=benchmark):
                ui.main()
            summary = json.loads((output / 'ui-results.json').read_bytes())
            self.assertEqual(summary['requestedSuites'], ['perf-benchmark'])
            self.assertFalse(summary['fullRun'])

    def test_bad_ui_receipts_do_not_hide_later_suites(self):
        receipts = {
            'truncated': ('{"passed":', 0),
            'wrong-shape': ('[]', 0),
            'wrong-flag': ('{"passed": "false", "checks": 99}', 0),
            'bad-exit': ('{"passed": true, "checks": 99}', 2),
            'stability': (json.dumps({
                'passed': False, 'error': 'One idle screen changed',
                'scenarios': [{'scenario': 'Current lobby', 'stable': True},
                              {'scenario': 'HUD idle on Last game', 'stable': False}],
            }), 1),
            'too-deep': ('[' * 5000 + ']' * 5000, 0),
            'healthy': ('{"passed": true, "checks": ["first", "second"]}', 0),
        }

        def run_suite(command, timeout, visible):
            path = Path(command[-1])
            contents, code = receipts[path.parent.name]
            path.write_text(contents, encoding='utf-8-sig')
            return code

        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder) / 'results'
            with patch.object(ui, 'SUITES', tuple(receipts)), \
                 patch.object(sys, 'argv', ['runner', folder, str(output)]), \
                 patch.object(hidden_desktop, 'available', return_value=True), \
                 patch.object(ui.hidden_desktop, 'run', side_effect=run_suite):
                with self.assertRaisesRegex(SystemExit, '6 of 7 suites failed'):
                    ui.main()
            summary = json.loads((output / 'ui-results.json').read_bytes())
            self.assertEqual(summary['results'], [{'suite': 'healthy', 'checks': 2}])
            self.assertEqual(summary['totalChecks'], 2)
            self.assertTrue(summary['fullRun'])
            self.assertEqual(set(summary['seconds']), set(receipts))
            self.assertEqual(len(summary['failures']), 6)
            self.assertIn('exit 2', summary['failures'][3])
            self.assertIn('HUD idle on Last game', summary['failures'][4])
            self.assertNotIn('Current lobby', summary['failures'][4])

    def test_capture_reports_only_complete_image_files_listed_in_its_receipt(self):
        # A one-pixel PNG, so the fixture exercises real image bytes.
        png = base64.b64decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk'
                               '+A8AAQUBAScY42YAAAAASUVORK5CYII=')
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / 'outside.png').write_bytes(png)
            cases = [
                ('valid', True, ['one.png', 'two.png'], 0),
                ('empty', True, [], 0),
                ('wrong-flag', 'false', ['one.png'], 0),
                ('process-failed', True, ['one.png'], 3),
                ('wrong-list', True, 'one.png', 0),
                ('wrong-name', True, [7], 0),
                ('missing', True, ['one.png', 'missing.png'], 0),
                ('extension', True, ['two.txt'], 0),
                ('truncated', True, ['short.png'], 0),
                ('renamed-file', True, ['text.png'], 0),
                ('directory', True, ['dir.png'], 0),
                ('duplicate', True, ['one.png', 'one.png'], 0),
                ('traversal', True, ['../outside.png'], 0),
                ('absolute', True, [str(root / 'outside.png')], 0),
            ]
            for case, passed, images, code in cases:
                requested = root / case
                requested.mkdir()
                # The runner expands Windows short names in the temporary path.
                output = requested.resolve()

                def run_capture(command, timeout, visible):
                    self.assertEqual(command[1:], ['--ui-capture-no-drags', str(output)])
                    self.assertFalse(visible)
                    for name in ('one.png', 'two.png', 'two.txt'):
                        (output / name).write_bytes(png)
                    (output / 'short.png').write_bytes(png[:-6])
                    (output / 'text.png').write_bytes(b'another file')
                    (output / 'dir.png').mkdir()
                    (output / 'result.json').write_text(json.dumps({'passed': passed, 'images': images}),
                                                        encoding='utf-8-sig')
                    return code

                with self.subTest(case=case), patch.object(sys, 'argv', ['runner', folder, str(requested)]), \
                     patch.object(hidden_desktop, 'available', return_value=True), \
                     patch.object(hidden_desktop, 'run', side_effect=run_capture), \
                     patch.object(sys, 'stdout', new_callable=io.StringIO) as printed:
                    if case == 'valid':
                        capture.main()
                        self.assertEqual(printed.getvalue().splitlines()[:2], [str(output / name) for name in images])
                        self.assertIn('2 windows captured', printed.getvalue())
                    else:
                        with self.assertRaises(SystemExit):
                            capture.main()
                        self.assertEqual(printed.getvalue(), '')

    def test_guide_options_capture_is_hidden_and_uses_only_sample_data(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            output = root / 'guide'
            args = ['runner', folder, str(output), '--guide-options']
            with patch.object(hidden_desktop, 'available', return_value=True), \
                 patch.object(hidden_desktop, 'run', return_value=1) as launch:
                for extra in (['--state', folder], ['--visible'], ['--grid-drags']):
                    with self.subTest(extra=extra), patch.object(sys, 'argv', args + extra), \
                         patch.object(sys, 'stderr', new_callable=io.StringIO), self.assertRaises(SystemExit):
                        capture.main()
                launch.assert_not_called()
                with patch.object(sys, 'argv', args), self.assertRaisesRegex(SystemExit, 'No receipt'):
                    capture.main()
                launch.assert_called_once_with([str(root / 'LobbyWatch.exe'), '--guide-options-capture',
                                                str(output)], 180, False)

    def test_grid_drags_require_an_explicit_capture_option(self):
        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder).resolve() / 'captures'
            with patch.object(sys, 'argv', ['runner', folder, str(output), '--grid-drags']), \
                 patch.object(hidden_desktop, 'available', return_value=True), \
                 patch.object(hidden_desktop, 'run', return_value=1) as launch:
                with self.assertRaisesRegex(SystemExit, 'No receipt'):
                    capture.main()
            launch.assert_called_once_with([str(Path(folder).resolve() / 'LobbyWatch.exe'),
                                            '--ui-capture-with-grid-drags', str(output)], 180, False)

    def test_older_build_cannot_fall_back_to_a_capture_that_drags(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            output, state = root / 'captures', root / 'state'
            with patch.object(sys, 'argv', ['runner', folder, str(output), '--state', str(state)]), \
                 patch.object(hidden_desktop, 'available', return_value=True), \
                 patch.object(hidden_desktop, 'run', return_value=2) as launch:
                with self.assertRaisesRegex(SystemExit, 'Rebuild LobbyWatch'):
                    capture.main()
            launch.assert_called_once_with([str(root / 'LobbyWatch.exe'), '--ui-capture-no-drags',
                                            str(output), str(state)], 180, False)

    def test_hidden_desktop_never_falls_back_to_an_ordinary_non_windows_launch(self):
        with patch.object(hidden_desktop, 'available', return_value=False), \
             patch.object(hidden_desktop.subprocess, 'run') as start:
            with self.assertRaisesRegex(OSError, 'Run this tool with Windows Python'):
                hidden_desktop.run(['LobbyWatch.exe', '--ui-capture'], 180)
        start.assert_not_called()

    def test_ui_tools_require_installed_windows_python_before_creating_outputs(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for runner in (ui, capture):
                with self.subTest(runner=runner.__name__), \
                     patch.object(sys, 'argv', ['runner', str(root), str(root / 'results')]), \
                     patch.object(hidden_desktop, 'available', return_value=False), \
                     patch.object(hidden_desktop.shutil, 'which', side_effect=lambda name, **_: 'wslpath' if name == 'wslpath' else None), \
                     patch.object(hidden_desktop.subprocess, 'run') as start, \
                     patch.object(hidden_desktop, 'run') as launch:
                    with self.assertRaisesRegex(SystemExit, 'Run this tool with Windows Python'):
                        runner.main()
                    start.assert_not_called()
                    launch.assert_not_called()
                    self.assertFalse((root / 'results').exists())

    def test_wsl_delegates_both_tools_with_absolute_windows_paths(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            app, output, state = root / 'app files', root / 'test outputs', root / 'fixture state'
            paths = {str(app): r'C:\fixture\app files', str(output): r'C:\fixture\test outputs',
                     str(state): r'C:\fixture\fixture state'}
            python = '/mnt/c/Python 314/python.exe'
            wslpath = '/usr/bin/wslpath'
            store_aliases = str(root / 'Microsoft' / 'WindowsApps')

            for runner, options, forwarded in ((ui, [], []), (capture, ['--state', str(state)], ['--state', paths[str(state)]]),
                                               (capture, ['--grid-drags'], ['--grid-drags'])):
                script = str(Path(runner.__file__).resolve())
                paths[script] = rf'C:\fixture\source files\tools\{runner.__name__}.py'

                def translate(command, *, text):
                    self.assertEqual(command[:2], [wslpath, '-w'])
                    self.assertTrue(text)
                    return paths[command[-1]] + '\n'

                with self.subTest(runner=runner.__name__), \
                     patch.object(sys, 'argv', ['runner', str(app), str(output), *options]), \
                     patch.object(hidden_desktop, 'available', return_value=False), \
                     patch.object(hidden_desktop.os, 'get_exec_path', return_value=[store_aliases, '/usr/bin']), \
                     patch.object(hidden_desktop.shutil, 'which', side_effect=[wslpath, python]) as which, \
                     patch.object(hidden_desktop.subprocess, 'check_output', side_effect=translate) as convert, \
                     patch.object(hidden_desktop.subprocess, 'run', return_value=subprocess.CompletedProcess([], 17)) as delegate, \
                     patch.object(hidden_desktop, 'run') as launch:
                    with self.assertRaises(SystemExit) as exit_status:
                        runner.main()
                    self.assertEqual(exit_status.exception.code, 17)
                    which.assert_called_with('python.exe', path='/usr/bin')
                    self.assertEqual(convert.call_count, 4 if '--state' in options else 3)
                    delegate.assert_called_once_with([python, paths[script], paths[str(app)], paths[str(output)], *forwarded], check=False)
                    launch.assert_not_called()
                    self.assertFalse(output.exists())
