"""One local run at a time, with consent and progress in the existing terminal."""
from contextlib import contextmanager
import ctypes
from ctypes import wintypes
import os
import sys
from validation_progress import Progress


def report(message):
    print(message, file=sys.stderr, flush=True)


def confirm():
    if not (sys.stdin and sys.stdin.isatty() and sys.stderr and sys.stderr.isatty()):
        raise SystemExit('Local run blocked. A person must approve in an interactive terminal.')
    report('This may cause lag, sound or focus changes. Type RUN to start once, or Enter to cancel.')
    if sys.stdin.readline().strip() != 'RUN':
        raise SystemExit('Cancelled before launch.')


@contextmanager
def exclusive_run():
    # A concurrent request must fail immediately, never queue behind the current job.
    if os.name != 'nt':
        yield
        return
    # Share a reservation even when each command uses a different temp directory.
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateMutexW.argtypes = [ctypes.c_void_p, wintypes.BOOL, wintypes.LPCWSTR]
    kernel.CreateMutexW.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    handle = kernel.CreateMutexW(None, False, r'Local\LobbyWatchDevelopmentRun')
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        if ctypes.get_last_error() == 183:  # ERROR_ALREADY_EXISTS
            raise SystemExit('Another LobbyWatch job is already running. Nothing queued.')
        yield
    finally:
        kernel.CloseHandle(handle)


@contextmanager
def approved_run(task, steps, *, allow_hosted=False):
    # Only the offline and packaging jobs in the hosted workflows may run unattended.
    hosted = (allow_hosted and os.environ.get('GITHUB_ACTIONS') == 'true'
              and os.environ.get('RUNNER_ENVIRONMENT') == 'github-hosted')
    total = len(steps)
    report(f'LobbyWatch | {task} | {total} steps: {", ".join(steps)}')
    if not hosted:
        confirm()

    progress = Progress(steps)
    def step(number):
        progress.start(number)
        report(f'[{number}/{total}] {task} | {steps[number - 1]}')

    step.finish = progress.finish
    with exclusive_run():
        report('Starting. Press Ctrl+C to stop.')
        try:
            yield step
        except KeyboardInterrupt:
            progress.finish("Stopped")
            raise SystemExit(f'Stopped: {task}') from None
        except BaseException:
            progress.finish("Failed")
            report(f'Did not finish successfully: {task}')
            raise
        else:
            progress.finish("Passed")
            report(f'Finished: {task}')
