"""Exercise the public download updater with local documents and release metadata."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from update_download_links import DOWNLOAD, published_tag, update_links


class DownloadLinkTests(unittest.TestCase):
    def setUp(self):
        self.temp = TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.readme = self.root / 'README.md'
        self.guide = self.root / 'docs/USER_GUIDE.md'
        self.guide.parent.mkdir()
        source = Path(__file__).resolve().parents[1]
        for path in (self.readme, self.guide):
            path.write_bytes((source / path.relative_to(self.root)).read_bytes())
        self.zip = 'LobbyWatch-v99.2.10-win-x64.zip'
        self.release = dict(tag_name='v99.2.10', draft=False, prerelease=False, assets=[
            dict(name=self.zip, state='uploaded'), dict(name=self.zip + '.sha256', state='uploaded')])

    def test_latest_zip_checksum_and_example_advance_together(self):
        tag = published_tag(self.release)
        update_links(self.root, tag)
        url = f'{DOWNLOAD}/{tag}/{self.zip}'
        self.assertIn(f']({url})', self.readme.read_text('utf-8'))
        guide = self.guide.read_text('utf-8')
        self.assertIn(f']({url})', guide)
        self.assertIn(f']({url}.sha256)', guide)
        self.assertIn(f'Get-FileHash .\\{self.zip} -Algorithm SHA256', guide)
        before = self.readme.read_bytes(), self.guide.read_bytes()
        update_links(self.root, tag)
        self.assertEqual(before, (self.readme.read_bytes(), self.guide.read_bytes()))

    def test_skip_unpublished_preview_and_incomplete_releases(self):
        for changes in (dict(draft=True), dict(prerelease=True), dict(tag_name='v99.2.10-rc.1'),
                        dict(assets=self.release['assets'][:1]), dict(assets=self.release['assets'][1:])):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                published_tag(self.release | changes)

    def test_missing_example_leaves_both_documents_unchanged(self):
        self.guide.write_bytes(self.guide.read_bytes().replace(b'Get-FileHash', b'OtherCommand'))
        before = self.readme.read_bytes(), self.guide.read_bytes()
        with self.assertRaises(ValueError):
            update_links(self.root, 'v99.2.10')
        self.assertEqual(before, (self.readme.read_bytes(), self.guide.read_bytes()))
