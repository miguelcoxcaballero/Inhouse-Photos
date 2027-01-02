"""Exercise Android SDK selection without installing Flutter or opening the network."""
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("prepare_android_build.sh").resolve()
ROOT = SCRIPT.parents[2]


@unittest.skipUnless(os.name == "posix" and shutil.which("bash"), "The Android build runs on Linux")
class AndroidToolchain(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name) / "copy with spaces"
        self.mobile = self.root / "mobile"
        self.mobile.mkdir(parents=True)
        self.pubspec = self.mobile / "pubspec.yaml"
        self.record = self.root / "invoked"

    def call(self, operation, **variables):
        env = dict(os.environ, PATH=str(self.root) + os.pathsep + os.environ["PATH"],
                   RUNNER_TEMP=str(self.root / "tools"), GITHUB_PATH=str(self.root / "paths"),
                   RECORD=str(self.record))
        return subprocess.run(["bash", str(SCRIPT), operation], cwd=self.root, text=True,
                              capture_output=True, env={**env, **variables})

    def stub(self, name, contents):
        file = self.root / name
        file.parent.mkdir(exist_ok=True, parents=True)
        file.write_text("#!/bin/sh\nset -eu\n" + contents + "\n")
        file.chmod(0o700)

    def test_selects_all_reviewed_sdks_including_windows_line_endings(self):
        for sdk in ("3.44.8", "3.47.1", "3.47.2"):
            with self.subTest(sdk=sdk):
                self.pubspec.write_bytes(f"environment:\r\n  flutter: {sdk}\r\ndependencies:\r\n  flutter:\r\n    sdk: flutter\r\n".encode())
                result = self.call("version")
                self.assertEqual(result.returncode, 0, result.stderr)
                version, commit = result.stdout.split()
                self.assertEqual(version, sdk)
                self.assertRegex(commit, "^[0-9a-f]{40}$")

    def test_unknown_or_ambiguous_constraint_cannot_invoke_git(self):
        self.stub("git", 'touch "$RECORD"')
        for value in ("", "  flutter: --help", "  flutter: 3.47.4", "  flutter: 3.47.1\n  flutter: 3.44.8"):
            with self.subTest(value=value):
                self.pubspec.write_text(value + "\n")
                self.assertNotEqual(self.call("install").returncode, 0)
                self.assertFalse(self.record.exists())

    def test_mismatch_refuses_to_launch_or_register_the_downloaded_tools(self):
        self.pubspec.write_text("  flutter: 3.47.1\n")
        self.stub("git", 'if [ "$1" != clone ]; then echo unexpected; fi')
        self.stub("tools/flutter/bin/flutter", 'touch "$RECORD"')
        result = self.call("install")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("reviewed SDK commit", result.stderr)
        self.assertFalse((self.root / "paths").exists())
        self.assertFalse(self.record.exists())

    def test_generation_honors_each_core_and_enforces_the_lock(self):
        self.stub("flutter", 'echo "flutter $*" >> "$RECORD"\necho "Flutter $VERSION available"')
        self.stub("dart", 'echo "dart $*" >> "$RECORD"')
        self.stub("inhouse/prepare-mobile.sh", 'echo generate-clients > "$RECORD"')
        self.pubspec.write_text("  flutter: 3.44.8\n")
        self.assertNotEqual(self.call("generate", VERSION="3.47.2").returncode, 0)
        self.assertNotIn("pub get", self.record.read_text())
        self.assertEqual(self.call("generate", VERSION="3.44.8").returncode, 0)
        self.assertIn("flutter pub get --enforce-lockfile", self.record.read_text())
        self.assertIn("dart run bin/generate_keys.dart", self.record.read_text())
        for version in ("3.47.1", "3.47.2"):
            self.pubspec.write_text(f"  flutter: {version}\n")
            self.assertEqual(self.call("generate").returncode, 0)
            self.assertEqual(self.record.read_text(), "generate-clients\n")

    def test_both_release_and_emulator_use_the_same_toolchain(self):
        for workflow in ("publish-inhouse-android.yml", "verify-inhouse-android-device.yml"):
            content = (ROOT / ".github" / "workflows" / workflow).read_text()
            for step in ("install", "generate"):
                self.assertEqual(content.count("bash .github/scripts/prepare_android_build.sh " + step), 1)
