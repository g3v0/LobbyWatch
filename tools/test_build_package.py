"""Offline package-boundary regressions using tiny files, never dotnet or Warcraft."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

import build_package as package


class ObservationSourceTests(unittest.TestCase):
    def test_runtime_has_no_ocr_or_desktop_capture(self):
        root = Path(__file__).resolve().parents[1]
        apis = ('windows.media.ocr', 'ocrengine', 'copyfromscreen', 'bitblt(', 'printwindow(',
                'pytesseract', 'tesseractengine', 'imagegrab.grab', 'windows.graphics.capture')
        hits = []
        for folder in (
            'monitor/App', 'monitor/Core', 'library/Wc3.SimpleApi',
        ):
            for path in (root / folder).rglob('*'):
                if path.suffix not in {'.cs', '.csproj', '.py'} or {'obj', 'bin', 'UiFixtures'} & set(path.parts):
                    continue
                source = path.read_text(encoding='utf-8-sig').lower()
                hits.extend((path.relative_to(root), api) for api in apis if api in source)
        self.assertEqual(hits, [])


class PackageBoundaryTests(unittest.TestCase):
    def test_recovery_address_is_included_in_public_build_and_refresh(self):
        (self.root / 'decoder-host.txt').write_bytes(b'maps.example.org\n')
        self.build()
        self.build(True)
        _, manifest = package.verify_package(self.output)
        self.assertIn('decoder-host.txt', manifest)
        self.assertEqual((self.output / 'decoder-host.txt').read_bytes(), b'maps.example.org\n')

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='lobbywatch-package-test-')
        self.addCleanup(self.temporary.cleanup)
        self.base = Path(self.temporary.name)
        self.root = self.base / 'source'
        self.output = self.base / 'release'
        self.archive = self.base / 'release-win-x64.zip'
        self.calls = 0
        self.trusted_manifest = None
        for directory, names in (
            ('', package.PUBLIC_ROOT), ('docs', package.PUBLIC_DOCS), ('docs/images', package.PUBLIC_IMAGES),
            ('contracts', package.PUBLIC_CONTRACTS), ('licenses', package.PUBLIC_LICENSES),
        ):
            for name in names:
                self.write(self.root / directory / name, 'fixture ' + directory + '/' + name)

    @staticmethod
    def write(path, text):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding='utf-8')

    def link(self, link, target, directory=False):
        """Create a symlink, or skip where Windows withholds that privilege."""
        try:
            link.symlink_to(target, target_is_directory=directory)
        except OSError as error:
            if getattr(error, 'winerror', None) == 1314:
                self.skipTest('Creating symlinks needs Developer Mode or an elevated shell on Windows')
            raise

    def publish(self, root, output):
        self.calls += 1
        self.assertEqual(root, self.root)
        for name in (*package.EXECUTABLES, 'LobbyWatch.dll', 'Core.dll', 'LobbyWatch.runtimeconfig.json',
                     'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll',
                     'runtimes/win-x64/native/WebView2Loader.dll',
                     'de/System.Windows.Forms.resources.dll'):
            self.write(output / name, 'synthetic native output ' + name)
        (output / 'LobbyWatch.exe').write_bytes(b'runtime\\LobbyWatch.dll\0')

    def build(self, package_only=False, publish=None):
        archive = package.build_package(self.root, self.output, package_only, publish or self.publish,
                                        prior_manifest_sha256=self.trusted_manifest if package_only else None)
        self.trusted_manifest = package.digest(self.output / package.MANIFEST)
        return archive

    def refresh_manifest_and_archive(self, *, record=True):
        manifest = {name: package.digest(path) for name, path in package.package_files(self.output).items()
                    if name != package.MANIFEST}
        self.write(self.output / package.MANIFEST, json.dumps(manifest))
        if record:
            self.trusted_manifest = package.digest(self.output / package.MANIFEST)
        with zipfile.ZipFile(self.archive, 'w') as zipped:
            for name, path in package.package_files(self.output).items():
                zipped.write(path, 'release/' + name)

    def test_fresh_package_uses_explicit_inventory(self):
        for relative in ('docs/private.pcapng', 'docs/new-unreviewed.md', 'contracts/session-keys.json',
                         'licenses/secrets.txt', 'unlisted/captured-map.w3x',
                         '.dependencies/python/private.pcap', 'unlisted/capture.pcapng'):
            self.write(self.root / relative, 'must never enter a release')
        self.assertEqual(self.build(), self.archive)
        self.assertEqual(self.calls, 1)
        raw, manifest = package.verify_package(self.output)
        package.verify_archive(self.archive, self.output, raw, manifest)
        self.assertFalse(any(name.startswith(('python/', 'tools/')) for name in manifest))
        self.assertNotIn('known-cheats.json', manifest)
        self.assertIn('licenses/StormLib.txt', manifest)
        self.assertTrue(set(manifest).isdisjoint({'tools/mpqcli.exe', 'tools/reader.pdb',
                                                 'licenses/mpqcli.txt', 'licenses/CLI11.txt', 'licenses/hash-library.txt'}))
        self.assertIn('runtime/de/System.Windows.Forms.resources.dll', manifest)
        self.assertEqual([name for name in manifest if '/' not in name and name.endswith('.exe')], ['LobbyWatch.exe'])
        self.assertIn('runtime/LobbyWatch.Cli.exe', manifest)
        self.assertIn('runtime/LobbyWatch.MapReader.exe', manifest)
        self.assertIn('runtime/LobbyWatch.HandleProbe.exe', manifest)
        self.assertNotIn(package.MANIFEST, manifest)
        self.assertFalse(any('private' in name or 'capture' in name or 'session-keys' in name
                             or 'unreviewed' in name for name in manifest))

    def test_launcher_must_bind_to_the_runtime_subfolder(self):
        def flat(root, output):
            self.publish(root, output)
            (output / 'LobbyWatch.exe').write_bytes(b'LobbyWatch.dll\0')
        with self.assertRaisesRegex(package.PackageError, 'launcher'):
            self.build(publish=flat)

    def test_hive_requires_the_winforms_sdk_and_loader(self):
        for missing in ('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll',
                        'runtimes/win-x64/native/WebView2Loader.dll'):
            with self.subTest(missing=missing):
                def incomplete(root, output):
                    self.publish(root, output)
                    (output / missing).unlink()
                with self.assertRaisesRegex(package.PackageError, 'Missing WebView2'):
                    self.build(publish=incomplete)

    def test_public_build_refuses_tool_executable_from_publish(self):
        def unexpected(root, output):
            self.publish(root, output)
            self.write(output / 'tools/reader.exe', 'personal')
        with self.assertRaisesRegex(package.PackageError, 'Unexpected development artifact'):
            self.build(publish=unexpected)

    def test_distribution_excludes_local_assemblies_and_automation(self):
        for needle in (
            '--workspace-smoke', '--design-preview', '--ui-capture', '--hive-browser-capture',
        ):
            with self.subTest(marker=needle):
                def contaminated(root, output):
                    self.publish(root, output)
                    (output / 'LobbyWatch.dll').write_bytes(needle.encode('utf-16-le'))
                with self.assertRaisesRegex(package.PackageError, 'Development code'):
                    self.build(publish=contaminated)

    def test_shipped_guides_link_only_to_packaged_files(self):
        # The checkout includes source files that readers of the Windows ZIP do not have.
        for source, name in package.source_inventory(package.ROOT):
            if source.suffix == '.md':
                (self.root / name).write_bytes(source.read_bytes())
        self.assertEqual(package.missing_links(self.root), [])

    def test_package_rejects_a_document_link_to_an_excluded_file(self):
        self.write(self.root / 'README.md', '[Old report](docs/private-report.md)')
        with self.assertRaisesRegex(package.PackageError, 'documentation has missing links'):
            self.build()
        self.assertFalse(self.output.exists())
        self.assertFalse(self.archive.exists())

    def test_package_rejects_a_reference_link_to_an_excluded_file(self):
        self.write(self.root / 'docs/private-report.md', 'fixture excluded by the package inventory')
        self.write(self.root / 'README.md', '[Old report][private-report]\n\n'
                   '[private-report]: docs/private-report.md\n')
        with self.assertRaisesRegex(package.PackageError, r'README\.md: docs/private-report\.md'):
            self.build()
        self.assertFalse(self.output.exists())
        self.assertFalse(self.archive.exists())

    def test_package_accepts_current_local_and_external_document_links(self):
        self.write(self.root / 'README.md', '[Guide](docs/USER_GUIDE.md) [Publisher](https://example.test/releases)\n'
                   '[Release notes][notes] and [release site][site]\n\n'
                   '[notes]: docs/RELEASE_NOTES.md\n'
                   '[site]: https://example.test/releases\n')
        self.build()
        package.verify_package(self.output)

    def test_full_build_rejects_nonempty_output_without_mutation(self):
        self.write(self.output / 'catalog.sqlite', 'private catalog')
        with self.assertRaises(package.PackageError):
            self.build()
        self.assertEqual((self.output / 'catalog.sqlite').read_text(), 'private catalog')
        self.assertEqual(self.calls, 0)
        self.assertFalse(self.archive.exists())

    def test_full_build_rejects_existing_zip_even_with_empty_output(self):
        self.output.mkdir()
        self.archive.write_bytes(b'prior archive')
        with self.assertRaises(package.PackageError):
            self.build()
        self.assertEqual(self.archive.read_bytes(), b'prior archive')
        self.assertEqual(self.calls, 0)

    def test_package_only_requires_prior_manifest(self):
        self.output.mkdir()
        for name in package.EXECUTABLES:
            self.write(self.output / name, 'unmanifested')
        with self.assertRaises(package.PackageError):
            self.build(True)
        self.assertFalse(self.archive.exists())

    def test_package_only_rejects_changed_file(self):
        self.build()
        old_archive = self.archive.read_bytes()
        self.write(self.output / 'runtime/Core.dll', 'unverified modification')
        with self.assertRaises(package.PackageError):
            self.build(True)
        self.assertEqual(self.archive.read_bytes(), old_archive)
        self.assertEqual((self.output / 'runtime/Core.dll').read_text(), 'unverified modification')

    def test_package_only_rejects_unexpected_file(self):
        self.build()
        self.write(self.output / 'game.pcapng', 'private traffic')
        with self.assertRaises(package.PackageError):
            self.build(True)
        self.assertTrue((self.output / 'game.pcapng').exists())

    def test_package_only_rejects_missing_file(self):
        self.build()
        (self.output / 'runtime/Core.dll').unlink()
        with self.assertRaises(package.PackageError):
            self.build(True)

    def test_package_only_rejects_links_even_to_empty_directories(self):
        self.build()
        target = self.base / 'outside'
        target.mkdir()
        self.link(self.output / 'alias', target, directory=True)
        with self.assertRaises(package.PackageError):
            self.build(True)

    def test_source_symlink_is_rejected_before_build(self):
        target = self.base / 'private'
        target.write_text('private')
        source = self.root / 'README.md'
        source.unlink()
        self.link(source, target)
        with self.assertRaises(package.PackageError):
            self.build()
        self.assertEqual(self.calls, 0)
        self.assertFalse(self.output.exists())

    def test_output_symlink_ancestor_is_rejected(self):
        target = self.base / 'destination'
        target.mkdir()
        link = self.base / 'redirect'
        self.link(link, target, directory=True)
        with self.assertRaises(package.PackageError):
            package.build_package(self.root, link / 'release', publish=self.publish)
        self.assertEqual(list(target.iterdir()), [])

    def test_package_only_rejects_stale_zip_contents(self):
        self.build()
        with zipfile.ZipFile(self.archive) as zipped:
            payload = {name: zipped.read(name) for name in zipped.namelist()}
        payload['release/runtime/Core.dll'] = b'old unrelated binary'
        with zipfile.ZipFile(self.archive, 'w') as zipped:
            for name, content in payload.items():
                zipped.writestr(name, content)
        before = self.archive.read_bytes()
        with self.assertRaises(package.PackageError):
            self.build(True)
        self.assertEqual(self.archive.read_bytes(), before)

    def test_package_only_rejects_zip_extra_entries(self):
        self.build()
        with zipfile.ZipFile(self.archive, 'a') as zipped:
            zipped.writestr('release/private.pcap', b'private')
        with self.assertRaises(package.PackageError):
            self.build(True)

    def test_manifest_rejects_duplicate_keys(self):
        self.build()
        sha = hashlib.sha256(b'anything').hexdigest()
        self.write(self.output / package.MANIFEST, '{"Core.dll":"' + sha + '","Core.dll":"' + sha + '"}')
        with self.assertRaises(package.PackageError):
            self.build(True)

    def test_manifest_rejects_path_traversal_and_case_collisions(self):
        self.build()
        manifest = json.loads((self.output / package.MANIFEST).read_text())
        for name in ('../outside', '/outside', 'C:/outside', 'x\\outside', 'runtime/core.DLL'):
            with self.subTest(name=name):
                modified = dict(manifest)
                modified[name] = '0' * 64
                self.write(self.output / package.MANIFEST, json.dumps(modified))
                with self.assertRaises(package.PackageError):
                    self.build(True)

    def test_missing_source_preserves_verified_prior_package(self):
        self.build()
        old_manifest = (self.output / package.MANIFEST).read_bytes()
        old_archive = self.archive.read_bytes()
        (self.root / 'licenses' / package.PUBLIC_LICENSES[0]).unlink()
        self.write(self.root / 'README.md', 'new documentation')
        with self.assertRaises(package.PackageError):
            self.build(True)
        self.assertEqual((self.output / package.MANIFEST).read_bytes(), old_manifest)
        self.assertEqual(self.archive.read_bytes(), old_archive)

    def test_verified_refresh_keeps_binaries_replaces_owned_resources(self):
        self.write(self.root / 'docs/internal/notes.md', 'owner reference')
        self.build()
        binary = (self.output / 'runtime/Core.dll').read_bytes()
        self.write(self.output / 'docs/legacy-research.pcapng', 'old manifested private input')
        self.write(self.output / 'Core.pdb', 'debug symbols from a prior candidate')
        self.refresh_manifest_and_archive()
        self.write(self.root / 'README.md', 'new reviewed documentation')
        self.write(self.root / 'CHANGELOG.md', 'updated public changelog')
        self.build(True)
        self.assertEqual(self.calls, 1)
        self.assertFalse((self.output / 'tools/reader.exe').exists())
        self.assertEqual((self.output / 'runtime/Core.dll').read_bytes(), binary)
        self.assertEqual((self.output / 'README.md').read_text(), 'new reviewed documentation')
        self.assertEqual((self.output / 'CHANGELOG.md').read_text(), 'updated public changelog')
        self.assertFalse((self.output / 'docs/legacy-research.pcapng').exists())
        self.assertFalse((self.output / 'Core.pdb').exists())
        self.assertTrue((self.output / 'docs/RELEASE_NOTES.md').is_file())
        self.assertTrue((self.output / 'docs/ARCHITECTURE.md').is_file())
        self.assertTrue((self.output / 'docs/WHAT_LOBBYWATCH_READS.md').is_file())
        self.assertFalse((self.output / 'docs/internal/notes.md').exists())
        raw, manifest = package.verify_package(self.output)
        package.verify_archive(self.archive, self.output, raw, manifest)

    def test_verified_refresh_can_create_missing_zip(self):
        self.build()
        self.archive.unlink()
        self.build(True)
        self.assertTrue(self.archive.is_file())
        self.assertEqual(self.calls, 1)

    def test_unexpected_build_artifact_never_reaches_output(self):
        for unexpected in ('unlisted/key.bin', 'Core.pdb', 'runtimes/win-x64/native/unreviewed.dll',
                           'Unreviewed.exe', 'System.Unreviewed.dll', 'Unreviewed.xml'):
            with self.subTest(path=unexpected):
                def dirty_publish(root, output):
                    self.publish(root, output)
                    self.write(output / unexpected, 'unreviewed build output')
                with self.assertRaisesRegex(package.PackageError, 'Unexpected build/package artifact'):
                    self.build(publish=dirty_publish)
                self.assertFalse(self.output.exists())
                self.assertFalse(self.archive.exists())

    def test_refresh_requires_an_independent_build_record(self):
        self.build()
        with self.assertRaisesRegex(package.PackageError, 'trusted build record'):
            package.build_package(self.root, self.output, package_only=True)
        self.write(self.output / 'runtime/Core.dll', 'changed but self-consistent')
        self.refresh_manifest_and_archive(record=False)
        with self.assertRaisesRegex(package.PackageError, 'trusted build record'):
            self.build(True)

    def test_consistent_manifest_cannot_authorize_an_extra_binary(self):
        self.build()
        self.write(self.output / 'Unreviewed.dll', 'unexpected')
        self.refresh_manifest_and_archive()
        with self.assertRaisesRegex(package.PackageError, 'Unexpected build/package artifact'):
            self.build(True)

    def test_build_output_link_is_rejected_before_resource_copy(self):
        private = self.base / 'private'
        self.write(private / 'python.exe', 'untouched outside file')
        def redirected_publish(root, output):
            self.publish(root, output)
            self.link(output / 'python', private, directory=True)
        with self.assertRaises(package.PackageError):
            self.build(publish=redirected_publish)
        self.assertEqual((private / 'python.exe').read_text(), 'untouched outside file')
        self.assertFalse(self.output.exists())

    def stub_dotnet(self, cmd, check, env=None, cwd=None):
        if any('MapReader.csproj' in arg for arg in cmd):
            self.output.mkdir(exist_ok=True)
            self.assertIn('-p:PublishAot=true', cmd)
            self.write(Path(cmd[cmd.index('-o') + 1]) / 'LobbyWatch.MapReader.exe', 'native metadata reader')
            self.write(Path(cmd[cmd.index('-o') + 1]) / 'LobbyWatch.MapReader.pdb', 'symbols')

    def test_reader_publish_requires_single_native_exe(self):
        for outputs in [(), ('LobbyWatch.MapReader.exe', 'Wc3.Mpq.dll')]:
            def invalid_publish(cmd, check, env=None, cwd=None):
                if any('MapReader.csproj' in arg for arg in cmd):
                    for name in outputs:
                        self.write(Path(cmd[cmd.index('-o') + 1]) / name, 'unexpected publish')
            with patch.object(package, 'windows', side_effect=str), \
                    patch.object(package.subprocess, 'run', side_effect=invalid_publish):
                with self.assertRaisesRegex(package.PackageError, 'reader publish inventory'):
                    package.publish_executables(self.root, self.output)
                self.assertFalse((self.output / 'LobbyWatch.MapReader.exe').exists())

    def test_publish_uses_isolated_build_outputs_and_limits_concurrency(self):
        with patch.object(package, 'windows', side_effect=str), \
                patch.object(package.subprocess, 'run', side_effect=self.stub_dotnet) as run:
            package.publish_executables(self.root, self.output)
        self.assertEqual(run.call_count, 4)
        self.assertEqual((self.output / 'LobbyWatch.MapReader.exe').read_text(), 'native metadata reader')
        for call in run.call_args_list:
            command = call.args[0]
            build = Path(command[command.index('--artifacts-path') + 1])
            self.assertTrue(build.is_relative_to(self.base) and not build.is_relative_to(self.root))
            self.assertFalse(build.is_relative_to(self.output))
            self.assertIn('--maxcpucount:1', command)
            self.assertIn('-p:PublishMapReaderSeparately=true', command)
            self.assertIn('-p:BuildInParallel=false', command)
            self.assertEqual(call.kwargs['cwd'], self.root)

    def test_offline_publish_does_not_restore(self):
        with patch.object(package, 'windows', side_effect=str), patch.object(package.subprocess, 'run', side_effect=self.stub_dotnet) as run:
            package.publish_executables(self.root, self.output, offline=True)
        self.assertEqual(run.call_count, 4)
        for call in run.call_args_list:
            self.assertIn('-p:LobbyWatchDistribution=true', call.args[0])
            self.assertIn('--no-restore', call.args[0])
            self.assertIn('-p:LobbyWatchUseRestoredAssets=true', call.args[0])
            self.assertIn('-p:NuGetAudit=false', call.args[0])

    def test_refresh_rejects_a_tool_even_if_already_in_the_manifest(self):
        self.build()
        self.write(self.output / 'Tools/reader.exe', 'old tool')
        self.refresh_manifest_and_archive()
        old_archive = self.archive.read_bytes()
        with self.assertRaisesRegex(package.PackageError, 'fresh build'):
            self.build(True)
        self.assertEqual(self.archive.read_bytes(), old_archive)

    def test_manifested_nonresource_private_file_is_not_republished(self):
        self.build()
        self.write(self.output / 'private.pcapng', 'old private input')
        self.refresh_manifest_and_archive()
        old_archive = self.archive.read_bytes()
        with self.assertRaises(package.PackageError):
            self.build(True)
        self.assertEqual(self.archive.read_bytes(), old_archive)

    def test_commit_failure_restores_prior_package(self):
        self.build()
        old_manifest = (self.output / package.MANIFEST).read_bytes()
        old_archive = self.archive.read_bytes()
        self.write(self.root / 'README.md', 'new documentation')
        with patch.object(package.os, 'replace', side_effect=OSError('synthetic ZIP commit failure')):
            with self.assertRaises(OSError):
                self.build(True)
        self.assertEqual((self.output / package.MANIFEST).read_bytes(), old_manifest)
        self.assertEqual(self.archive.read_bytes(), old_archive)

    def test_build_failure_preserves_empty_output(self):
        self.output.mkdir()
        def failed_publish(root, output):
            self.write(output / 'partial.dll', 'partial')
            raise RuntimeError('synthetic build failure')
        with self.assertRaises(RuntimeError):
            self.build(publish=failed_publish)
        self.assertEqual(list(self.output.iterdir()), [])
        self.assertFalse(self.archive.exists())

    def test_changed_package_during_refresh_is_preserved_and_refused(self):
        self.build()
        original_copy = package.shutil.copy2
        def concurrent_edit(source, target, *args, **kwargs):
            if Path(source) == self.root / 'README.md':
                self.write(self.output / 'runtime/Core.dll', 'concurrent edit')
            return original_copy(source, target, *args, **kwargs)
        with patch.object(package.shutil, 'copy2', side_effect=concurrent_edit):
            with self.assertRaises(package.PackageError):
                self.build(True)
        self.assertEqual((self.output / 'runtime/Core.dll').read_text(), 'concurrent edit')


if __name__ == '__main__':
    unittest.main()
