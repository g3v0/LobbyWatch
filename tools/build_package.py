"""Build a fresh Windows package, or refresh a previously manifested package.

Only reviewed source files enter the bundle. Existing packages are never used as
unverified build scratch space. Keep the printed manifest SHA-256 with the build
record. For --package-only pass it as --prior-manifest-sha256, independently of
the folder being refreshed. Without that record, build in a fresh directory.
No app, game, or capture process is launched here.
"""
import argparse
import hashlib
import json
import os
import pathlib
import re
import shutil
import stat
import subprocess
import tempfile
import zipfile
from check_docs import missing_links
from run_approval import approved_run

ROOT = pathlib.Path(__file__).resolve().parents[1]
MANIFEST = 'package-manifest.json'
EXECUTABLES = ('LobbyWatch.exe', 'LobbyWatch.HandleProbe.exe', 'LobbyWatch.Cli.exe', 'LobbyWatch.MapReader.exe')
PACKAGED_EXECUTABLES = frozenset([EXECUTABLES[0], *(f'runtime/{name}' for name in EXECUTABLES[1:])])
# Reviewed root publish inventory. Runtime filenames come from the 10.0.15 win-x64
# Microsoft.NETCore.App and Windows Forms RuntimeList.xml files for SDK 10.0.115.
# Review this list when changing the SDK. Never derive it from a folder being packaged.
RUNTIME_FILES = frozenset("""
Accessibility.dll Microsoft.CSharp.dll Microsoft.DiaSymReader.Native.amd64.dll
Microsoft.VisualBasic.Core.dll Microsoft.VisualBasic.Forms.dll Microsoft.VisualBasic.dll
Microsoft.Win32.Primitives.dll Microsoft.Win32.Registry.AccessControl.dll Microsoft.Win32.Registry.dll
Microsoft.Win32.SystemEvents.dll System.AppContext.dll System.Buffers.dll System.CodeDom.dll
System.Collections.Concurrent.dll System.Collections.Immutable.dll System.Collections.NonGeneric.dll
System.Collections.Specialized.dll System.Collections.dll System.ComponentModel.Annotations.dll
System.ComponentModel.DataAnnotations.dll System.ComponentModel.EventBasedAsync.dll
System.ComponentModel.Primitives.dll System.ComponentModel.TypeConverter.dll System.ComponentModel.dll
System.Configuration.ConfigurationManager.dll System.Configuration.dll System.Console.dll System.Core.dll
System.Data.Common.dll System.Data.DataSetExtensions.dll System.Data.dll System.Design.dll
System.Diagnostics.Contracts.dll System.Diagnostics.Debug.dll System.Diagnostics.DiagnosticSource.dll
System.Diagnostics.EventLog.Messages.dll System.Diagnostics.EventLog.dll
System.Diagnostics.FileVersionInfo.dll System.Diagnostics.PerformanceCounter.dll
System.Diagnostics.Process.dll System.Diagnostics.StackTrace.dll
System.Diagnostics.TextWriterTraceListener.dll System.Diagnostics.Tools.dll
System.Diagnostics.TraceSource.dll System.Diagnostics.Tracing.dll System.DirectoryServices.dll
System.Drawing.Common.dll System.Drawing.Design.dll System.Drawing.Primitives.dll System.Drawing.dll
System.Dynamic.Runtime.dll System.Formats.Asn1.dll System.Formats.Nrbf.dll System.Formats.Tar.dll
System.Globalization.Calendars.dll System.Globalization.Extensions.dll System.Globalization.dll
System.IO.Compression.Brotli.dll System.IO.Compression.FileSystem.dll System.IO.Compression.Native.dll
System.IO.Compression.ZipFile.dll System.IO.Compression.dll System.IO.FileSystem.AccessControl.dll
System.IO.FileSystem.DriveInfo.dll System.IO.FileSystem.Primitives.dll System.IO.FileSystem.Watcher.dll
System.IO.FileSystem.dll System.IO.IsolatedStorage.dll System.IO.MemoryMappedFiles.dll
System.IO.Packaging.dll System.IO.Pipelines.dll System.IO.Pipes.AccessControl.dll System.IO.Pipes.dll
System.IO.UnmanagedMemoryStream.dll System.IO.dll System.Linq.AsyncEnumerable.dll
System.Linq.Expressions.dll System.Linq.Parallel.dll System.Linq.Queryable.dll System.Linq.dll
System.Memory.dll System.Net.Http.Json.dll System.Net.Http.dll System.Net.HttpListener.dll
System.Net.Mail.dll System.Net.NameResolution.dll System.Net.NetworkInformation.dll System.Net.Ping.dll
System.Net.Primitives.dll System.Net.Quic.dll System.Net.Requests.dll System.Net.Security.dll
System.Net.ServerSentEvents.dll System.Net.ServicePoint.dll System.Net.Sockets.dll
System.Net.WebClient.dll System.Net.WebHeaderCollection.dll System.Net.WebProxy.dll
System.Net.WebSockets.Client.dll System.Net.WebSockets.dll System.Net.dll System.Numerics.Vectors.dll
System.Numerics.dll System.ObjectModel.dll System.Private.CoreLib.dll
System.Private.DataContractSerialization.dll System.Private.Uri.dll System.Private.Windows.Core.dll
System.Private.Windows.GdiPlus.dll System.Private.Xml.Linq.dll System.Private.Xml.dll
System.Reflection.DispatchProxy.dll System.Reflection.Emit.ILGeneration.dll
System.Reflection.Emit.Lightweight.dll System.Reflection.Emit.dll System.Reflection.Extensions.dll
System.Reflection.Metadata.dll System.Reflection.Primitives.dll System.Reflection.TypeExtensions.dll
System.Reflection.dll System.Resources.Extensions.dll System.Resources.Reader.dll
System.Resources.ResourceManager.dll System.Resources.Writer.dll
System.Runtime.CompilerServices.Unsafe.dll System.Runtime.CompilerServices.VisualC.dll
System.Runtime.Extensions.dll System.Runtime.Handles.dll System.Runtime.InteropServices.JavaScript.dll
System.Runtime.InteropServices.RuntimeInformation.dll System.Runtime.InteropServices.dll
System.Runtime.Intrinsics.dll System.Runtime.Loader.dll System.Runtime.Numerics.dll
System.Runtime.Serialization.Formatters.dll System.Runtime.Serialization.Json.dll
System.Runtime.Serialization.Primitives.dll System.Runtime.Serialization.Xml.dll
System.Runtime.Serialization.dll System.Runtime.dll System.Security.AccessControl.dll
System.Security.Claims.dll System.Security.Cryptography.Algorithms.dll
System.Security.Cryptography.Cng.dll System.Security.Cryptography.Csp.dll
System.Security.Cryptography.Encoding.dll System.Security.Cryptography.OpenSsl.dll
System.Security.Cryptography.Pkcs.dll System.Security.Cryptography.Primitives.dll
System.Security.Cryptography.ProtectedData.dll System.Security.Cryptography.X509Certificates.dll
System.Security.Cryptography.Xml.dll System.Security.Cryptography.dll System.Security.Permissions.dll
System.Security.Principal.Windows.dll System.Security.Principal.dll System.Security.SecureString.dll
System.Security.dll System.ServiceModel.Web.dll System.ServiceProcess.dll
System.Text.Encoding.CodePages.dll System.Text.Encoding.Extensions.dll System.Text.Encoding.dll
System.Text.Encodings.Web.dll System.Text.Json.dll System.Text.RegularExpressions.dll
System.Threading.AccessControl.dll System.Threading.Channels.dll System.Threading.Overlapped.dll
System.Threading.Tasks.Dataflow.dll System.Threading.Tasks.Extensions.dll
System.Threading.Tasks.Parallel.dll System.Threading.Tasks.dll System.Threading.Thread.dll
System.Threading.ThreadPool.dll System.Threading.Timer.dll System.Threading.dll
System.Transactions.Local.dll System.Transactions.dll System.ValueTuple.dll System.Web.HttpUtility.dll
System.Web.dll System.Windows.Extensions.dll System.Windows.Forms.Design.Editors.dll
System.Windows.Forms.Design.dll System.Windows.Forms.Primitives.dll System.Windows.Forms.dll
System.Windows.dll System.Xml.Linq.dll System.Xml.ReaderWriter.dll System.Xml.Serialization.dll
System.Xml.XDocument.dll System.Xml.XPath.XDocument.dll System.Xml.XPath.dll System.Xml.XmlDocument.dll
System.Xml.XmlSerializer.dll System.Xml.dll System.dll WindowsBase.dll clretwrc.dll clrgc.dll clrgcexp.dll
clrjit.dll coreclr.dll createdump.exe hostfxr.dll hostpolicy.dll mscordaccore.dll
mscordaccore_amd64_amd64_10.0.1526.53008.dll mscordbi.dll mscorlib.dll mscorrc.dll msquic.dll
netstandard.dll
""".split())
EXCLUDED_MARKERS = (
    b'--design-preview', b'--workspace-smoke', b'--ui-capture', b'--hive-browser-capture',
)
PRODUCT_FILES = frozenset(EXECUTABLES) | {
    'Core.dll', 'LobbyWatch.dll', 'LobbyWatch.HandleProbe.dll', 'LobbyWatch.Cli.dll', 'Wc3.Mpq.dll', 'Wc3.SimpleApi.dll',
    'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.Core.xml', 'Microsoft.Web.WebView2.WinForms.dll',
    'Microsoft.Web.WebView2.WinForms.xml', 'WebView2Loader.dll',
}
# Add reviewed files deliberately. Future docs/resources do not enter by accident.
PUBLIC_DOCS = (
    'README.md', 'USER_GUIDE.md', 'SUPPORTED_MAPS.md', 'WHAT_LOBBYWATCH_READS.md',
    'RELEASE_NOTES.md', 'ARCHITECTURE.md',
)
PUBLIC_CONTRACTS = ('README.md', 'catalog.schema.json')
PUBLIC_LICENSES = (
    'WebView2-LICENSE.txt', 'WebView2-NOTICE.txt',
    'dotnet-LICENSE.txt', 'dotnet-THIRD-PARTY-NOTICES.txt',
    'StormLib.txt', 'MapDash.txt', 'WC3-Local-API.txt', 'w3gjs.txt',
)
PUBLIC_ROOT = ('decoder-host.txt', 'README.md', 'CHANGELOG.md', 'THIRD_PARTY_NOTICES.md', 'LICENSE',
               'CONTRIBUTING.md', 'SECURITY.md')
# Screenshots and map icons used by the README and user guide.
PUBLIC_IMAGES = (
    'monitor.png', 'getting-started.png', 'matches.png', 'players.png', 'player-colors.png',
    'custom-games.png', 'joined-lobby.png',
    'setup-welcome.png', 'setup-maps.png', 'setup-displays.png', 'settings-general-pending.png',
    'settings-review-window.png', 'settings-maps.png', 'settings-map-updates.png', 'settings-in-game.png',
    'settings-host-warnings.png', 'settings-displays.png', 'settings-labels-and-alerts.png',
    'settings-reset.png', 'settings-updates.png', 'settings-monitoring.png', 'settings-monitoring-intervals.png',
    'simple-folder-path.png', 'simple-history.png', 'cleanup-flagged.png', 'cleanup-rename.png',
    'cleanup-missing.png', 'catalog-series.png', 'catalog-updates.png', 'matches-options.png',
    'match-review.png', 'legion-recovery.png',
    'map-trusted-disk.svg', 'map-trusted-advertised.svg',
    'map-fake-disk.svg', 'map-fake-advertised.svg',
    'map-cheat-disk.svg', 'map-cheat-advertised.svg',
    'map-older-disk.svg', 'map-older-advertised.svg',
    'map-review-disk.svg', 'map-review-advertised.svg',
    'map-conflict.svg',
    'map-variant-disk.svg', 'map-variant-advertised.svg',
    'map-unverified-disk.svg', 'map-unverified-advertised.svg',
    'map-newer-disk.svg', 'map-newer-advertised.svg',
    'map-unknown-disk.svg', 'map-unknown-advertised.svg',
)
REFRESH_DIRECTORIES = (
    'tools', 'licenses', 'docs', 'contracts',
)
RUNTIME_CULTURES = ('cs', 'de', 'es', 'fr', 'it', 'ja', 'ko', 'pl', 'pt-BR', 'ru', 'tr', 'zh-Hans', 'zh-Hant')
RUNTIME_RESOURCES = ('System.Windows.Forms.resources.dll', 'Microsoft.VisualBasic.Forms.resources.dll',
                     'System.Windows.Forms.Primitives.resources.dll', 'System.Windows.Forms.Design.resources.dll')


class PackageError(ValueError):
    pass


def windows(path):
    return str(path) if os.name == 'nt' else subprocess.check_output(
        ['wslpath', '-w', str(path)], text=True).strip()


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def reject_links(path):
    """Check ancestors before resolving; resolve() alone hides redirected input."""
    for part in (path, *path.parents):
        try:
            info = part.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) & 0x400:
            raise PackageError(f'Symlink/reparse point is not allowed: {part}')


def source_inventory(root):
    files = [(root / name, name) for name in PUBLIC_ROOT]
    for directory, names in (('docs', PUBLIC_DOCS), ('docs/images', PUBLIC_IMAGES), ('contracts', PUBLIC_CONTRACTS),
                             ('licenses', PUBLIC_LICENSES)):
        files.extend((root / directory / name, f'{directory}/{name}') for name in names)
    for source, _ in files:
        reject_links(source)
        if not source.is_file():
            raise PackageError(f'Missing reviewed package input: {source}')
    return files


def package_files(directory):
    reject_links(directory)
    if not directory.is_dir():
        raise PackageError(f'Package directory is missing: {directory}')
    result = {}
    for parent, directories, names in os.walk(directory, followlinks=False):
        for name in directories + names:
            path = pathlib.Path(parent) / name
            reject_links(path)
            info = path.lstat()
            if not stat.S_ISDIR(info.st_mode) and not stat.S_ISREG(info.st_mode):
                raise PackageError(f'Nonregular package entry: {path}')
        for name in names:
            path = pathlib.Path(parent) / name
            relative = path.relative_to(directory).as_posix()
            result[relative] = path
    return result


def relative_name(name):
    if not isinstance(name, str) or not name or '\\' in name or ':' in name:
        return False
    path = pathlib.PurePosixPath(name)
    return not path.is_absolute() and name == path.as_posix() and all(
        part not in ('.', '..', '') and not part.endswith((' ', '.')) for part in name.split('/'))


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise PackageError(f'Duplicate manifest path: {key}')
        result[key] = value
    return result


def verify_package(directory, expected_manifest=None):
    files = package_files(directory)
    if MANIFEST not in files or files[MANIFEST].stat().st_size > 8 * 1024 * 1024:
        raise PackageError('A bounded prior package-manifest.json is required for --package-only')
    raw = files[MANIFEST].read_bytes()
    if expected_manifest is not None and raw != expected_manifest:
        raise PackageError('Package manifest changed during packaging')
    try:
        manifest = json.loads(raw, object_pairs_hook=unique_object)
    except (ValueError, UnicodeError) as error:
        raise PackageError('Invalid prior package manifest') from error
    if not isinstance(manifest, dict) or not manifest or len(manifest) > 10000:
        raise PackageError('Invalid prior package manifest inventory')
    folded = set()
    for name, sha256 in manifest.items():
        if not relative_name(name) or name == MANIFEST or name.casefold() in folded:
            raise PackageError(f'Unsafe or duplicate package path: {name}')
        folded.add(name.casefold())
        if not isinstance(sha256, str) or not re.fullmatch('[0-9a-f]{64}', sha256):
            raise PackageError(f'Invalid package hash: {name}')
    if set(files) != set(manifest) | {MANIFEST}:
        raise PackageError('Package file set differs from its manifest; choose a fresh output directory')
    for name, expected in manifest.items():
        if digest(files[name]) != expected:
            raise PackageError(f'Package file differs from its manifest: {name}')
    if not PACKAGED_EXECUTABLES <= manifest.keys():
        raise PackageError('Prior package is missing a required Windows executable')
    return raw, manifest


def verify_archive(archive, directory, raw_manifest, manifest):
    reject_links(archive)
    if not archive.exists():
        return
    if not archive.is_file():
        raise PackageError(f'Archive destination is not a regular file: {archive}')
    expected = {f'{directory.name}/{name}': sha for name, sha in manifest.items()}
    expected[f'{directory.name}/{MANIFEST}'] = hashlib.sha256(raw_manifest).hexdigest()
    try:
        with zipfile.ZipFile(archive) as zipped:
            names = zipped.namelist()
            if len(names) != len(expected) or set(names) != set(expected):
                raise PackageError('Existing ZIP does not match the prior package; move it before refreshing')
            for entry in zipped.infolist():
                if stat.S_ISLNK(entry.external_attr >> 16):
                    raise PackageError('Existing ZIP contains a symlink')
                with zipped.open(entry) as stream:
                    if hashlib.file_digest(stream, 'sha256').hexdigest() != expected[entry.filename]:
                        raise PackageError('Existing ZIP is stale or changed; move it before refreshing')
    except (zipfile.BadZipFile, OSError) as error:
        raise PackageError('Existing ZIP could not be verified') from error


def publish_executables(root, output, offline=False):
    dotnet = shutil.which('dotnet') or '/mnt/c/Program Files/dotnet/dotnet.exe'
    environment = dict(os.environ)
    # The native reader's linker uses vswhere to find the Windows C++ toolchain.
    installer = pathlib.Path(os.environ.get('ProgramFiles(x86)', '')) / 'Microsoft Visual Studio/Installer'
    if (installer / 'vswhere.exe').is_file():
        environment['PATH'] = environment.get('PATH', '') + os.pathsep + str(installer)
    # A normal solution build has symbols. Reusing those DLLs can put the
    # developer's source path in the ZIP even if no .pdb file is published.
    artifacts = windows(output.parent / 'build')

    def publish(project, destination, properties):
        command = [
            dotnet, 'publish', windows(root / f'monitor/{project}.csproj'),
            '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '--artifacts-path', artifacts, '-o', windows(destination),
            '-p:DebugType=none', '-p:CopyOutputSymbolsToPublishDirectory=false',
            '-p:PublishMapReaderSeparately=true',
            '-p:LobbyWatchDistribution=true',
            '--maxcpucount:1', '-p:BuildInParallel=false', '--nologo', *properties,
        ]
        if offline:
            command.extend(['--no-restore', '-p:LobbyWatchUseRestoredAssets=true', '-p:NuGetAudit=false'])
        subprocess.run(command, check=True, env=environment, cwd=root)

    publish('App/LobbyWatch', output, ['-p:PublishSingleFile=false', '-p:LobbyWatchPortableLayout=true'])
    for project in ('HandleProbe/HandleProbe', 'Cli/LobbyWatch.Cli'):
        publish(project, output, ['-p:PublishSingleFile=false'])
    with tempfile.TemporaryDirectory(prefix='map-reader-', dir=output.parent) as temporary:
        reader = pathlib.Path(temporary)
        publish('MapReader/MapReader', reader, ['-p:PublishAot=true'])
        files = package_files(reader)
        exe = 'LobbyWatch.MapReader.exe'
        if exe not in files or any(not name.endswith('.pdb') for name in set(files) - {exe}):
            raise PackageError('Unexpected native map reader publish inventory')
        reject_links(output / exe)
        shutil.copy2(files[exe], output / exe)


def validate_final_inventory(output, public_paths):
    files = package_files(output)
    launcher = EXECUTABLES[0]
    runtime = {name.removeprefix('runtime/') for name in files if name.startswith('runtime/')}
    if not PACKAGED_EXECUTABLES <= files.keys():
        raise PackageError('Build did not produce every required Windows executable')
    if not {'LobbyWatch.dll', 'Core.dll'} <= runtime or b'runtime\\LobbyWatch.dll\0' not in files[launcher].read_bytes():
        raise PackageError('The desktop launcher must load its assemblies from runtime')
    browser = {'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll'}
    loaders = {'WebView2Loader.dll', 'runtimes/win-x64/native/WebView2Loader.dll'}
    if not browser <= runtime or loaders.isdisjoint(runtime):
        raise PackageError('Missing WebView2 files. Build a fresh Windows package.')
    runtime_json = {name[:-4] + suffix for name in EXECUTABLES if name != 'LobbyWatch.MapReader.exe'
                    for suffix in ('.deps.json', '.runtimeconfig.json')}
    for relative, file in files.items():
        name = relative.removeprefix('runtime/')
        if name.casefold().startswith((
            'tools/',
        )):
            raise PackageError(f'Unexpected development artifact in package: {name}')
        if name.casefold().endswith(('.dll', '.exe')):
            binary = file.read_bytes()
            if any(marker in binary or marker.decode().encode('utf-16-le') in binary for marker in EXCLUDED_MARKERS):
                raise PackageError(f'Development code in {name}')
        if relative in (MANIFEST, launcher) or relative in public_paths:
            continue
        if relative == name or name == launcher:
            raise PackageError(f'Unexpected build/package artifact: {relative}')
        path = pathlib.PurePosixPath(name)
        if len(path.parts) == 2 and path.parts[0] in RUNTIME_CULTURES and path.parts[1] in RUNTIME_RESOURCES:
            continue
        # WebView2 also ships the managed control's architecture-specific loader.
        if name == 'runtimes/win-x64/native/WebView2Loader.dll':
            continue
        # Any new non-runtime artifact or subdirectory requires deliberate review.
        if name not in PRODUCT_FILES and name not in RUNTIME_FILES and name not in runtime_json:
            raise PackageError(f'Unexpected build/package artifact: {name}')
    return files


def stage_refreshed_package(output, stage, prior_entries):
    """Carry forward verified desktop build outputs only."""
    for name in prior_entries:
        if name in PUBLIC_ROOT:
            continue
        if '/' not in name and name.lower().endswith('.pdb'):
            continue  # Older release packages included the build's debug symbols.
        if name.partition('/')[0] in REFRESH_DIRECTORIES:
            continue
        source = output / name
        reject_links(source)
        target = stage / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
        if digest(target) != prior_entries[name]:
            raise PackageError(f'Copied file differs from the trusted build: {name}')


def prepare_package_archive(stage, sources, pending_zip, package_name):
    # Reject redirected build output before copying a reviewed input over it.
    package_files(stage)
    for source, name in sources:
        reject_links(source)
        target = stage / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
    files = validate_final_inventory(stage, {name for _, name in sources})
    if broken := missing_links(stage):
        raise PackageError('Package documentation has missing links: ' + '; '.join(broken))
    manifest = {name: digest(path) for name, path in sorted(files.items()) if name != MANIFEST}
    (stage / MANIFEST).write_text(json.dumps(manifest, indent=2) + '\n', encoding='utf-8')
    verify_package(stage)
    with zipfile.ZipFile(pending_zip, 'x', zipfile.ZIP_DEFLATED) as zipped:
        for name, path in sorted(package_files(stage).items()):
            zipped.write(path, f'{package_name}/{name}')


def build_package(root, output, package_only=False, publish=None, *, offline=False,
                  prior_manifest_sha256=None, step=lambda number: None):
    step(1)
    root, output = pathlib.Path(root).absolute(), pathlib.Path(output).absolute()
    reject_links(root)
    reject_links(output)
    archive = output.parent / (output.name + '-win-x64.zip')
    reject_links(archive)
    if package_only:
        prior_manifest, prior_entries = verify_package(output)
        if not prior_manifest_sha256 or hashlib.sha256(prior_manifest).hexdigest() != prior_manifest_sha256.lower():
            raise PackageError('Refresh requires --prior-manifest-sha256 from the trusted build record')
        verify_archive(archive, output, prior_manifest, prior_entries)
        if any(name.casefold().startswith('tools/') for name in prior_entries):
            raise PackageError('Changing the distribution inputs requires a fresh build')
    elif (output.exists() and (not output.is_dir() or any(output.iterdir()))) or archive.exists():
        raise PackageError('Full builds require an empty/new output directory and no existing ZIP')
    sources = source_inventory(root)  # Preflight before publishing or changing prior output.
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=f'.{output.name}-package-', dir=output.parent) as temporary:
        scratch = pathlib.Path(temporary)
        stage = scratch / 'payload'
        stage.mkdir()
        step(2)
        if package_only:
            stage_refreshed_package(output, stage, prior_entries)
        else:
            published = scratch / 'published'
            published.mkdir()
            if publish is None:
                publish_executables(root, published, offline)
            else:
                publish(root, published)
            # Reject redirected files before moving anything into the final layout.
            launcher = EXECUTABLES[0]
            if launcher not in package_files(published):
                raise PackageError('Missing desktop launcher')
            (published / launcher).rename(stage / launcher)
            published.rename(stage / 'runtime')
        pending_zip = scratch / 'package.zip'
        step(3)
        prepare_package_archive(stage, sources, pending_zip, output.name)

        # Refuse late changes rather than overwriting a concurrently changed package.
        if package_only:
            verify_package(output, prior_manifest)
            verify_archive(archive, output, prior_manifest, prior_entries)
        elif (output.exists() and (not output.is_dir() or any(output.iterdir()))) or archive.exists():
            raise PackageError('Output/ZIP appeared or changed during the build')
        step(4)
        previous = scratch / 'previous'
        if output.exists():
            output.rename(previous)
        installed = False
        try:
            stage.rename(output)
            installed = True
            os.replace(pending_zip, archive)
        except BaseException:
            if installed:
                shutil.rmtree(output)
            if previous.exists():
                previous.rename(output)
            raise
    return archive


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--package-only', action='store_true',
                        help='Verify a prior package, refresh reviewed resources, then replace its ZIP')
    parser.add_argument('--prior-manifest-sha256',
                        help='SHA-256 from the prior trusted build log, required for --package-only')
    parser.add_argument('--output', type=pathlib.Path,
                        help='Fresh package directory; defaults to dist/LobbyWatch')
    parser.add_argument('--offline-build', action='store_true',
                        help='Publish using cached SDK assets only; do not restore packages')
    args = parser.parse_args()
    if args.package_only != bool(args.prior_manifest_sha256):
        parser.error('Use --package-only and --prior-manifest-sha256 together')
    output = args.output or ROOT / 'dist/LobbyWatch'
    steps = ['check inputs', 'refresh resources' if args.package_only else 'compile executables',
             'create and verify ZIP', 'save package']
    try:
        with approved_run(f'LobbyWatch package at {output}', steps, allow_hosted=True) as step:
            print(build_package(ROOT, output, args.package_only,
                                offline=args.offline_build, prior_manifest_sha256=args.prior_manifest_sha256, step=step))
            print('Package manifest SHA-256', digest(output / MANIFEST))
    except PackageError as error:
        parser.exit(1, f'Package refused: {error}\n')


if __name__ == '__main__':
    main()
