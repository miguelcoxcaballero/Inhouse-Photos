"""Never retry a failing test or accept an unverified Robolectric binary."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("test_android_native.sh")
RATE_LIMIT = ("Could not GET 'https://repo.maven.apache.org/maven2/org/robolectric/"
              "nativeruntime-dist-compat/1.0.16/nativeruntime-dist-compat-1.0.16.jar'. "
              "Received status code 429 from server: Too Many Requests")


@unittest.skipUnless(os.name == "posix" and shutil.which("bash") and shutil.which("sha256sum"), "Linux runner")
class NativeTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / "with spaces"
        self.root.mkdir()
        # A tiny local fixture exercises the exact verification and Gradle dispatch.
        data = SCRIPT.read_text()
        for kind in ("pom", "jar"):
            key = "download_runtime " + kind + " "
            original = data.split(key)[1].splitlines()[0]
            self.assertRegex(original, r"^[a-f0-9]{64}$")
            data = data.replace(key + original, key + hashlib.sha256(kind.encode()).hexdigest())
        (self.root / "run").write_text(data)
        self.stub("gradlew", '''
if [ "$1" != "--init-script" ]; then
  printf '%s\\n' "$@" > first
  echo "$MESSAGE"
  exit "$STATUS"
fi
test -s "$2"
shift 2
printf '%s\\n' "$@" > second
test "$(find "$INHOUSE_TEST_MAVEN" -type f |wc -l)" -eq 2
exit "$RETRY"
''')
        self.stub("curl", '''
echo curl >> downloads
for name do :; done
kind=$(echo "$name" | sed 's/.*\\.//')
if [ "$kind" = "$CORRUPT" ]; then kind=no; fi
printf '%s' "$kind" > "$name"
''')

    def stub(self, name, content):
        path = self.root / name
        path.write_text("#!/bin/sh\nset -eu\n" + content)
        path.chmod(0o700)

    def invoke(self, message=RATE_LIMIT, status=17, retry=0, corrupt=""):
        env = dict(os.environ, PATH=str(self.root) + os.pathsep + os.environ["PATH"],
                   RUNNER_TEMP=str(self.root), MESSAGE=message, STATUS=str(status),
                   RETRY=str(retry), CORRUPT=corrupt)
        return subprocess.run(["bash", "run", ":app:testReleaseUnitTest", "--tests", "a.b.PhotoResumeTest",
                               "-Ptarget-platform=android-arm64", "--no-daemon"], env=env, cwd=self.root,
                              text=True, capture_output=True)

    def test_existing_build_success_needs_no_download(self):
        self.assertEqual(self.invoke(status=0, message="OK").returncode, 0)
        self.assertFalse((self.root / "downloads").exists())

    def test_test_failure_and_unrelated_429_are_not_retried(self):
        for message in ["Failed test", RATE_LIMIT.replace("1.0.16", "1.0.17")]:
            self.assertEqual(self.invoke(message=message).returncode, 17)
            self.assertFalse((self.root / "downloads").exists())

    def test_the_same_release_tests_run_after_a_verified_retry(self):
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((self.root / "first").read_bytes(), (self.root / "second").read_bytes())
        self.assertEqual((self.root / "downloads").read_text().splitlines(), ["curl", "curl"])

    def test_failed_retry_stays_failed(self):
        self.assertEqual(self.invoke(retry=14).returncode, 14)

    def test_corrupt_mirror_is_never_passed_to_gradle(self):
        for kind in ("pom", "jar"):
            self.assertNotEqual(self.invoke(corrupt=kind).returncode, 0)
            self.assertFalse((self.root / "second").exists())
