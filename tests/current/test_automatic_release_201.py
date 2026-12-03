"""Automatic publishing uses the explicit patch version and never overwrites releases."""
import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('release_version', ROOT/'tools/next_release_version.py')
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)


class AutomaticRelease(unittest.TestCase):
    meta = {'version': '0.4.201.0'}

    def plan(self, tags=(), versions=()):
        return mod.release_plan(self.meta, list(tags), [{'versions': [{'version': v} for v in versions]}])

    def test_new_patch_is_published_without_increment(self):
        self.assertEqual(self.plan(['v0.4.200.0'], ['0.4.200.0']), 'publish')
        self.assertEqual(self.meta['version'], '0.4.201.0')

    def test_repeated_push_or_manual_retry_never_creates_next_version(self):
        self.assertEqual(self.plan(['v0.4.201.0'], ['0.4.201.0']), 'published')

    def test_existing_release_without_manifest_is_repaired(self):
        self.assertEqual(self.plan(['v0.4.201.0'], ['0.4.200.0']), 'repair')

    def test_manifest_without_tag_fails_closed(self):
        with self.assertRaises(ValueError):
            self.plan([], ['0.4.201.0'])

    def test_old_source_does_not_publish_or_repair_backwards(self):
        self.assertEqual(self.plan(['v0.4.203.0'], []), 'skip')
        self.assertEqual(self.plan([], ['0.4.202.0']), 'skip')
        self.assertEqual(self.plan(['v0.4.201.0', 'v0.4.202.0'], []), 'skip')

    def test_noncanonical_reserved_version_fails_closed(self):
        with self.assertRaises(ValueError):
            self.plan(['0.4.201.0'], [])

    def test_workflow_publish_only_after_tests_and_release_before_manifest(self):
        text = (ROOT/'.github/workflows/release.yml').read_text()
        self.assertIn('push:\n    branches: [main]', text)
        self.assertIn("github.event_name == 'push' || inputs.zatwierdzenie == 'PUBLIKUJ'", text)
        self.assertIn('python3 tools/next_release_version.py --plan', text)
        self.assertIn('contents: write', text)
        self.assertIn('cancel-in-progress: false', text)
        self.assertLess(text.index('python3 tools/run_tests.py'), text.index('dotnet publish'))
        self.assertLess(text.index('dotnet publish'), text.index('gh release create'))
        self.assertLess(text.index('python3 tools/update_manifest.py'), text.index('gh release create'))
        self.assertLess(text.index('gh release create'), text.index('git push origin HEAD:main'))
        self.assertIn('gh release download', text)
        self.assertIn('sha256sum', text)
        self.assertNotIn('git push --force', text)
        self.assertNotIn('autoUpdate', text)
