"""Replay both publication orders without a build, credentials or a network."""

import json
from pathlib import Path
import tempfile
import unittest

from inhouse.photos import Git, INHOUSE, Problem
from inhouse.stage_portal import stage, PAGES, ROOTS, RECEIPTS


class PublicationPages(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.repo = Git(self.root, offline=True)
        self.repo.run("init", "-q", "-b", "main")
        portal = Path(__file__).resolve().parents[2] / "portal"
        for name in PAGES:
            for prefix in ROOTS:
                path = self.root / (prefix + name)
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes((portal / name).read_bytes().replace(b"\r\n", b"\n"))
        self.stage_receipts("1.2.3", "2.3.4")
        (self.root / "private.txt").write_text("unchanged")
        self.repo.run("add", "--", ".")
        self.repo.run("commit", "-qm", "templates")
        self.repo.run("switch", "-q", "--detach")
        stage(self.repo)
        self.repo.run("commit", "-qm", "previous downloads")

    def stage_receipts(self, win, apk):
        root = INHOUSE.removesuffix(".git") + "/releases/download/"
        pc = root + f"server-v{win}/Inhouse-Photos-Server-"
        windows = {"Version": win, "InstallerUrl": pc + "Setup.exe", "Sha256": "a" * 64,
                   "FullInstallerUrl": pc + "Full-Setup.exe", "FullInstallerSha256": "b" * 64}
        android = {"version": apk, "apkUrl": root + f"v{apk}-a/Inhouse-Photos.apk", "sha256": "c" * 64}
        for name, value in zip(RECEIPTS, (windows, android)):
            (self.root / name).write_bytes((json.dumps(value) + "\n").encode())
        self.repo.run("add", "--", *RECEIPTS)
        return windows["FullInstallerUrl"], android["apkUrl"]

    def test_android_and_windows_preserve_the_other_platform(self):
        for win, apk, changed, receipt in (
            ("1.2.3", "2.3.5", "vincular.html", RECEIPTS[1]),
            ("1.2.4", "2.3.5", "servidor/index.html", RECEIPTS[0]),
            ("1.2.4", "2.3.6", "vincular.html", RECEIPTS[1]),
        ):
            urls = self.stage_receipts(win, apk)
            (self.root / receipt).write_bytes(b"ignore unstaged edits")
            before = self.repo.commit("HEAD")
            edited = {prefix + name for prefix in ROOTS for name in ("index.html", changed, "download-catalogue.js")}
            self.assertEqual(set(stage(self.repo)), edited)
            self.assertEqual(stage(self.repo), [])
            self.assertEqual(self.repo.commit("HEAD"), before)
            self.assertEqual(set(self.repo.text("diff", "--cached", "--name-only").splitlines()), edited | {receipt})
            self.repo.run("commit", "-qm", "publish")
            for name in PAGES:
                left, right = (self.repo.text("show", "HEAD:" + root + name) for root in ROOTS)
                self.assertEqual(left, right)
                for url in urls:
                    if name in ("index.html", "download-catalogue.js"):
                        self.assertIn(url, left)
            self.assertEqual(self.repo.text("show", "HEAD:private.txt"), "unchanged")

    def assert_rejected(self, reason):
        before = self.repo.text("write-tree")
        with self.assertRaisesRegex(Problem, reason):
            stage(self.repo)
        self.assertEqual(self.repo.text("write-tree"), before)

    def test_bad_receipt_cannot_update_either_mirror(self):
        path = self.root / RECEIPTS[1]
        data = json.loads(path.read_bytes())
        data["apkUrl"] = "https://example.invalid/Inhouse-Photos.apk"
        path.write_text(json.dumps(data))
        self.repo.run("add", "--", RECEIPTS[1])
        self.assert_rejected("verified download locations")

    def test_mirrors_with_different_templates_are_preserved(self):
        (self.root / "portal/index.html").write_text("custom")
        self.repo.run("add", "--", "portal/index.html")
        self.assert_rejected("templates disagree")

    def test_removed_android_link_fails_before_writing(self):
        for prefix in ROOTS:
            (self.root / (prefix + "vincular.html")).write_text("pair by USB")
            self.repo.run("add", "--", prefix + "vincular.html")
        self.assert_rejected("Missing android download")

    def test_requires_a_detached_publication(self):
        self.repo.run("switch", "-q", "-c", "development")
        self.assert_rejected("detached publication")
