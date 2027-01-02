"""Never retry a failing test or accept an unverified Robolectric binary."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("test_android_native.sh")
SDKS = ("9-robolectric-4913185-2-i7", "15-robolectric-12650502-i7")
PHOTO_TEST = "com.inhousesoftware.photos.MediaEditorPhotoExportTest"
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
        for kind in ("pom", "jar", *SDKS):
            prefix = "download_sdk " if kind in SDKS else "download_runtime "
            key = prefix + kind + " "
            original = data.split(key)[1].splitlines()[0]
            self.assertRegex(original, r"^[a-f0-9]{64}$")
            data = data.replace(key + original, key + hashlib.sha256(kind.encode()).hexdigest())
        (self.root / "run").write_text(data)
        self.stub("gradlew", '''
if [ -n "$EXPECT_SDK" ]; then
  for v in $EXPECT_SDK; do
    test "$(cat "$INHOUSE_TEST_SDK/android-all-instrumented-$v.jar")" = "$v"
  done
  for script do :; done
  grep -Fq "project.path == ':app'" "$script"
  grep -Fq "systemProperty 'robolectric.dependency.dir', System.getenv('INHOUSE_TEST_SDK')" "$script"
fi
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
for name do
  case "$name" in
    https://maven-central.storage-download.googleapis.com/*) test -z "$OFFLINE" || exit 22;;
  esac
done
basename=$(basename "$name")
case "$basename" in
  android-all-instrumented-*.jar) kind=$(echo "$basename" | sed 's/^android-all-instrumented-//;s/\\.jar$//');;
  *) kind=$(echo "$basename" | sed 's/.*\\.//');;
esac
if [ "$kind" = "$CORRUPT" ]; then kind=no; fi
printf '%s' "$kind" > "$name"
''')

    def stub(self, name, content):
        path = self.root / name
        path.write_text("#!/bin/sh\nset -eu\n" + content)
        path.chmod(0o700)

    def invoke(self, message=RATE_LIMIT, status=17, retry=0, corrupt="", photo=False, offline=""):
        env = dict(os.environ, PATH=str(self.root) + os.pathsep + os.environ["PATH"],
                   RUNNER_TEMP=str(self.root), MESSAGE=message, STATUS=str(status),
                   RETRY=str(retry), CORRUPT=corrupt, OFFLINE=offline,
                   EXPECT_SDK=" ".join(SDKS) if photo else "")
        args = ["bash", "run", ":app:testReleaseUnitTest", "--tests", "a.b.PhotoResumeTest"]
        if photo:
            args += ["--tests", PHOTO_TEST]
        return subprocess.run([*args, "-Ptarget-platform=android-arm64", "--no-daemon"], env=env, cwd=self.root,
                              text=True, capture_output=True)

    def test_existing_build_success_needs_no_download(self):
        self.assertEqual(self.invoke(status=0, message="OK").returncode, 0)
        self.assertFalse((self.root / "downloads").exists())

    def test_test_failure_and_unrelated_429_are_not_retried(self):
        for message in ["Failed test", RATE_LIMIT.replace("1.0.16", "1.0.17"),
                        RATE_LIMIT + "\n17 tests completed, 4 failed", RATE_LIMIT + "\nThere were failing tests."]:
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

    def test_photo_exports_use_both_sdks_and_keep_selected_tests(self):
        result = self.invoke(status=0, message="OK", photo=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        args = (self.root / "first").read_text().splitlines()
        self.assertEqual(args[:-1], [":app:testReleaseUnitTest", "--tests", "a.b.PhotoResumeTest", "--tests",
                                    PHOTO_TEST, "-Ptarget-platform=android-arm64", "--no-daemon", "--init-script"])
        self.assertEqual((self.root / "downloads").read_text().splitlines(), ["curl"] * 2)

    def test_sdk_fallback_after_unreachable_mirror(self):
        result = self.invoke(status=0, message="OK", photo=True, offline="yes")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual((self.root / "downloads").read_text().splitlines(), ["curl"] * 4)

    def test_corrupt_sdk_stops_before_gradle_without_switching_mirrors(self):
        for i, sdk in enumerate(SDKS, 1):
            with self.subTest(sdk=sdk):
                self.assertNotEqual(self.invoke(status=0, photo=True, corrupt=sdk).returncode, 0)
                self.assertFalse((self.root / "first").exists())
                downloads = self.root / "downloads"
                self.assertEqual(downloads.read_text().splitlines(), ["curl"] * i)
                downloads.unlink()

    def test_gradle_runtime_retry_reuses_verified_sdk_and_keeps_test_errors(self):
        result = self.invoke(photo=True, retry=21)
        self.assertEqual(result.returncode, 21, result.stderr)
        self.assertEqual((self.root / "first").read_bytes(), (self.root / "second").read_bytes())
        self.assertEqual((self.root / "downloads").read_text().splitlines(), ["curl"] * 4)
