import importlib.util
import json
import subprocess
import tempfile
import unittest
from pathlib import Path


spec = importlib.util.spec_from_file_location("windows_publication", Path(__file__).with_name("prepare_windows_publication.py"))
publication = importlib.util.module_from_spec(spec)
spec.loader.exec_module(publication)


class WindowsPublicationTest(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name) / "repository"
        self.root.mkdir()
        self.run_git("init", "--quiet")
        self.run_git("config", "user.name", "Verification")
        self.run_git("config", "user.email", "verification@example.invalid")
        (self.root / "desktop").mkdir()
        (self.root / "desktop" / "ServerApp.cs").write_text("verified Windows source")
        (self.root / "server").mkdir()
        (self.root / "server/package.json").write_text('{"version":"3.1.96"}\n')
        (self.root / publication.MANIFEST).write_text("old update manifest")
        self.source = self.commit("base")
        self.staged = {
            "Version": "1.2.17",
            "InstallerUrl": "https://github.com/miguelcoxcaballero/Inhouse-Photos/releases/download/server-v1.2.17/Inhouse-Photos-Server-Setup.exe",
            "Sha256": "a" * 64,
            "Notes": "Verified Windows release",
        }

    def tearDown(self):
        self.temp.cleanup()

    def run_git(self, *args):
        return subprocess.check_output(("git", "-C", str(self.root), *args), text=True, stderr=subprocess.STDOUT).strip()

    def commit(self, message):
        self.run_git("add", ".")
        self.run_git("commit", "--quiet", "-m", message)
        return self.run_git("rev-parse", "HEAD")

    def write_manifest(self):
        (self.root / publication.MANIFEST).write_text(json.dumps(self.staged))

    def test_refuses_a_concurrent_plugin_or_core_change(self):
        (self.root / "inhouse").mkdir()
        (self.root / "inhouse" / "versions.json").write_text('{"plugin":"new"}')
        target = self.commit("change the pinned extension")
        with self.assertRaisesRegex(ValueError, "inhouse/versions.json"):
            publication.require_same_windows_inputs(self.root, self.source, target)

    def test_preserves_a_newer_android_publication(self):
        (self.root / "android-update.json").write_text("new Android manifest")
        target = self.commit("publish Android")
        self.write_manifest()
        directory = self.root.parent / "publication"
        self.assertEqual(publication.stage_publication(self.root, self.source, target, directory), target)
        self.assertEqual((directory / "android-update.json").read_text(), "new Android manifest")
        self.assertEqual(json.loads((directory / publication.MANIFEST).read_text()), self.staged)
        self.assertEqual(self.run_git("-C", str(directory), "diff", "--name-only"), publication.MANIFEST)

    def test_refuses_changed_windows_source(self):
        (self.root / "desktop" / "ServerApp.cs").write_text("changed Windows source")
        target = self.commit("change Windows")
        self.write_manifest()
        with self.assertRaisesRegex(ValueError, "rebuild required"):
            publication.stage_publication(self.root, self.source, target, self.root.parent / "publication")

    def test_refuses_a_concurrent_windows_pointer_update(self):
        (self.root / publication.MANIFEST).write_text("another published manifest")
        target = self.commit("update pointer")
        self.write_manifest()
        with self.assertRaisesRegex(ValueError, "rebuild required"):
            publication.stage_publication(self.root, self.source, target, self.root.parent / "publication")

    def test_refuses_a_changed_shared_server_version(self):
        (self.root / "server/package.json").write_text('{"version":"3.1.97"}\n')
        target = self.commit("change shared version")
        with self.assertRaisesRegex(ValueError, "server/package.json"):
            publication.require_same_windows_inputs(self.root, self.source, target)

    def test_refuses_a_concurrent_oauth_update(self):
        (self.root / "inhouse-oauth.lock.json").write_text("updated lock")
        target = self.commit("change locked OAuth revision")
        with self.assertRaisesRegex(ValueError, "inhouse-oauth.lock.json"):
            publication.require_same_windows_inputs(self.root, self.source, target)

    def test_refuses_changed_embedded_public_download_assets(self):
        (self.root / "portal").mkdir()
        (self.root / "portal/index.html").write_text("changed embedded download page")
        target = self.commit("change public download asset")
        with self.assertRaisesRegex(ValueError, "portal/index.html"):
            publication.require_same_windows_inputs(self.root, self.source, target)

    def test_unified_version_preserves_the_legacy_installer_manifest_contract(self):
        self.staged["Version"] = "3.1.96"
        self.staged["InstallerUrl"] = self.staged["InstallerUrl"].replace("server-v1.2.17", "server-v3.1.96")
        self.write_manifest()
        self.assertEqual(publication.validate_manifest(self.root / publication.MANIFEST), self.staged)

    def test_rejects_an_untrusted_installer_url(self):
        self.staged["InstallerUrl"] = "https://example.invalid/installer.exe"
        self.write_manifest()
        with self.assertRaisesRegex(ValueError, "incompatible"):
            publication.validate_manifest(self.root / publication.MANIFEST)

    def test_rejects_malformed_or_oversized_manifests(self):
        for field, value in (("Version", "1.2"), ("Sha256", "A" * 64), ("Notes", "a" * 501)):
            with self.subTest(field=field):
                old = self.staged[field]
                self.staged[field] = value
                self.write_manifest()
                with self.assertRaises(ValueError):
                    publication.validate_manifest(self.root / publication.MANIFEST)
                self.staged[field] = old
        (self.root / publication.MANIFEST).write_text(" " * 4097)
        with self.assertRaisesRegex(ValueError, "download limit"):
            publication.validate_manifest(self.root / publication.MANIFEST)


if __name__ == "__main__":
    unittest.main()
