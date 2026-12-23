"""Run a program on a separate, hidden Windows desktop.

UI checks open real windows. On the desktop someone is using, those windows
appear over their work and take keyboard focus, and the person's own mouse and
keyboard disturb the checks in return. Windows lets a process create further
desktops in the same session. This isolates windows, but does not isolate
CPU/GPU load, sounds, or all input effects. Both runners require approval.

`run()` starts a command on such a desktop and waits for it. Pass
`visible=True` to use the ordinary desktop instead, which should only be done
when the person at the computer has agreed to it.
"""
import ctypes
from ctypes import wintypes
import os
from pathlib import Path
import shutil
import subprocess
import time

# Concurrent capture and test runners must not share windows or keyboard focus.
DESKTOP_NAME = f'LobbyWatchChecks-{os.getpid()}'
GENERIC_ALL = 0x10000000
CREATE_UNICODE_ENVIRONMENT = 0x00000400
CREATE_NO_WINDOW = 0x08000000
STARTF_FORCEOFFFEEDBACK = 0x00000080
WAIT_TIMEOUT = 0x102
INFINITE = 0xFFFFFFFF
WINDOWS_PYTHON_REQUIRED = 'Run this tool with Windows Python. From WSL, put an installed Windows python.exe on PATH.'


class STARTUPINFOW(ctypes.Structure):
    _fields_ = [('cb', wintypes.DWORD), ('lpReserved', wintypes.LPWSTR), ('lpDesktop', wintypes.LPWSTR),
                ('lpTitle', wintypes.LPWSTR), ('dwX', wintypes.DWORD), ('dwY', wintypes.DWORD),
                ('dwXSize', wintypes.DWORD), ('dwYSize', wintypes.DWORD), ('dwXCountChars', wintypes.DWORD),
                ('dwYCountChars', wintypes.DWORD), ('dwFillAttribute', wintypes.DWORD), ('dwFlags', wintypes.DWORD),
                ('wShowWindow', wintypes.WORD), ('cbReserved2', wintypes.WORD), ('lpReserved2', ctypes.c_void_p),
                ('hStdInput', wintypes.HANDLE), ('hStdOutput', wintypes.HANDLE), ('hStdError', wintypes.HANDLE)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [('hProcess', wintypes.HANDLE), ('hThread', wintypes.HANDLE),
                ('dwProcessId', wintypes.DWORD), ('dwThreadId', wintypes.DWORD)]


def available():
    return os.name == 'nt'


def delegate_to_windows_python(script, *arguments):
    """From WSL, run the same tool under Windows Python and return its exit status."""
    if available():
        return

    wslpath = shutil.which('wslpath')
    # The Microsoft Store execution alias can open a window if Python is absent.
    search_path = os.pathsep.join(directory for directory in os.get_exec_path()
                                  if Path(directory).name.casefold() != 'windowsapps')
    python = shutil.which('python.exe', path=search_path)
    if not wslpath or not python:
        raise SystemExit(WINDOWS_PYTHON_REQUIRED)

    def windows_path(path):
        return subprocess.check_output([wslpath, '-w', str(path.resolve())], text=True).strip()

    try:
        command = [python, windows_path(Path(script))]
        command.extend(windows_path(argument) if isinstance(argument, Path) else argument for argument in arguments)
        result = subprocess.run(command, check=False)
    except (OSError, subprocess.CalledProcessError) as error:
        raise SystemExit(f'{WINDOWS_PYTHON_REQUIRED}\n{error}') from error
    raise SystemExit(result.returncode)


def run(command, timeout, visible=False, *, process_tree=False):
    """Run `command` (a list) and return its exit code. Raises TimeoutError."""
    if not available():
        raise OSError(WINDOWS_PYTHON_REQUIRED)
    if visible and process_tree:
        raise ValueError('Process-tree checks require a hidden desktop')
    if visible:
        try:
            return subprocess.run(command, capture_output=True, timeout=timeout).returncode
        except subprocess.TimeoutExpired as error:
            raise TimeoutError(str(error)) from error
    user32 = ctypes.WinDLL('user32', use_last_error=True)
    kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
    user32.CreateDesktopW.restype = wintypes.HANDLE
    user32.CreateDesktopW.argtypes = [wintypes.LPCWSTR, wintypes.LPCWSTR, ctypes.c_void_p, wintypes.DWORD,
                                      wintypes.DWORD, ctypes.c_void_p]
    user32.CloseDesktop.argtypes = [wintypes.HANDLE]
    kernel32.CreateProcessW.argtypes = [wintypes.LPCWSTR, wintypes.LPWSTR, ctypes.c_void_p, ctypes.c_void_p,
                                        wintypes.BOOL, wintypes.DWORD, ctypes.c_void_p, wintypes.LPCWSTR,
                                        ctypes.POINTER(STARTUPINFOW), ctypes.POINTER(PROCESS_INFORMATION)]
    kernel32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    kernel32.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
    kernel32.TerminateProcess.argtypes = [wintypes.HANDLE, wintypes.UINT]
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]

    # Opens the desktop if an earlier run already created it.
    desktop = user32.CreateDesktopW(DESKTOP_NAME, None, None, 0, GENERIC_ALL, None)
    if not desktop:
        raise OSError(ctypes.get_last_error(), 'Could not create the hidden desktop')
    job = None
    try:
        startup = STARTUPINFOW()
        startup.cb = ctypes.sizeof(startup)
        startup.dwFlags = STARTF_FORCEOFFFEEDBACK
        startup.lpDesktop = 'WinSta0\\' + DESKTOP_NAME
        process = PROCESS_INFORMATION()
        line = ctypes.create_unicode_buffer(subprocess.list2cmdline([str(part) for part in command]))
        flags = CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS
        if process_tree:
            # Keep restarts on this runner's lifetime, including Ctrl+C and timeouts.
            kernel32.CreateJobObjectW.restype = wintypes.HANDLE
            kernel32.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
            kernel32.TerminateJobObject.argtypes = [wintypes.HANDLE, wintypes.UINT]
            kernel32.ResumeThread.argtypes = [wintypes.HANDLE]
            job = kernel32.CreateJobObjectW(None, None)
            if not job:
                raise OSError(ctypes.get_last_error(), 'Could not create a job for the update cycle')
            flags |= 0x00000004  # CREATE_SUSPENDED until the process is in the job.
        if not kernel32.CreateProcessW(None, line, None, None, False, flags,
                                       None, None, ctypes.byref(startup), ctypes.byref(process)):
            raise OSError(ctypes.get_last_error(), 'Could not start ' + str(command[0]))
        try:
            if job and (not kernel32.AssignProcessToJobObject(job, process.hProcess)
                        or kernel32.ResumeThread(process.hThread) == -1):
                raise OSError(ctypes.get_last_error(), 'Could not isolate the update process tree')
            # A single long native wait prevents Python from handling Ctrl+C.
            # Do not leave a hidden worker running after its controller stops.
            deadline = time.monotonic() + timeout
            while True:
                status = kernel32.WaitForSingleObject(process.hProcess, 200)
                if status == 0:
                    break
                if status != WAIT_TIMEOUT:
                    raise OSError(ctypes.get_last_error(), 'Could not wait for the UI worker')
                if time.monotonic() >= deadline:
                    raise TimeoutError(f'{command[0]} did not finish within {timeout} seconds')
            code = wintypes.DWORD()
            if not kernel32.GetExitCodeProcess(process.hProcess, ctypes.byref(code)):
                raise OSError(ctypes.get_last_error(), 'Could not read the UI worker exit code')
            return code.value
        except BaseException:
            if kernel32.WaitForSingleObject(process.hProcess, 0) == WAIT_TIMEOUT:
                kernel32.TerminateProcess(process.hProcess, 1)
                kernel32.WaitForSingleObject(process.hProcess, 5000)
            raise
        finally:
            kernel32.CloseHandle(process.hThread)
            kernel32.CloseHandle(process.hProcess)
    finally:
        if job:
            kernel32.TerminateJobObject(job, 1)
            kernel32.CloseHandle(job)
        user32.CloseDesktop(desktop)
