#!/usr/bin/env bash
# A fresh emulator with no personal account, external library or upload target.
set -euo pipefail
: "${RUNNER_TEMP:?}" "${ANDROID_HOME:?}" "${ANDROID_AVD_HOME:?}"
export ANDROID_SERIAL=emulator-5554
output="$RUNNER_TEMP/gallery"
mkdir -p "$output"
javac -d "$RUNNER_TEMP" .github/scripts/{CheckLaunch,CheckLaunchTest}.java
java -cp "$RUNNER_TEMP" CheckLaunchTest
# Compile before boot so that a cold Gradle build cannot leave the
# emulator idle or competing with the compiler for thirteen minutes.
(cd mobile && flutter build apk --debug --target-platform android-x64 --no-pub)
"$ANDROID_HOME/emulator/emulator" -avd photos-test -no-snapshot -no-audio -no-window -no-boot-anim \
  -port 5554 -cores 2 -memory 3072 -gpu swiftshader_indirect -camera-back none -camera-front none \
  >"$RUNNER_TEMP/device-boot.log" 2>&1 &
device_pid=$!
trap 'adb -s "$ANDROID_SERIAL" emu kill >/dev/null 2>&1 || true' EXIT
for attempt in $(seq 1 150); do
  if ! kill -0 "$device_pid" 2>/dev/null; then
    tail -60 "$RUNNER_TEMP/device-boot.log"
    exit 1
  fi
  if [[ $(adb shell getprop sys.boot_completed 2>/dev/null | tr -d '\r') = 1 ]]; then break; fi
  sleep 2
done
test "$(adb shell getprop sys.boot_completed | tr -d '\r')" = 1
adb shell input keyevent 82
adb shell svc power stayon true
adb shell settings put global window_animation_scale 0
adb shell settings put global transition_animation_scale 0
adb shell settings put global animator_duration_scale 0
# Do not recreate the launcher for density changes while its first
# activity is still starting. Never disable Android error dialogs.
function window_focus() {
  timeout 20s adb shell dumpsys window | sed -n '/mCurrentFocus=/p' | tr -d '\r'
}
function wait_for_home() {
  local focus restarted=false
  for attempt in $(seq 1 40); do
    focus=$(window_focus)
    if [[ $restarted == false && $focus == *"Application Not Responding: com.google.android.apps.nexuslauncher}"* ]]; then
      restarted=true
      echo "::warning::Pixel Launcher failed during emulator setup. Restarting only the launcher."
      adb shell am force-stop com.google.android.apps.nexuslauncher
      adb shell am start -W -a android.intent.action.MAIN -c android.intent.category.HOME
    elif [[ $focus == *"com.google.android.apps.nexuslauncher/"* || $focus == *"com.android.launcher3/"* ]]; then
      return 0
    fi
    sleep 1
  done
  echo "Launcher never took focus: $focus"
  return 1
}
wait_for_home
adb shell wm size 1080x2280
adb shell wm density 420
# Let the launcher finish the density change and the first-boot broadcasts
# before measuring the first translated ARM process on the x64 emulator.
adb shell am start -W -a android.intent.action.MAIN -c android.intent.category.HOME
# The first boot of Android 15 can keep dispatching unrelated broadcasts
# for minutes. Wait on the launcher and package manager we actually need.
if timeout 25s adb shell am wait-for-broadcast-idle >"$RUNNER_TEMP/boot-broadcasts.log"; then
  echo "Android is idle"
else
  status=$?
  [[ $status == 124 ]] || exit "$status"
  echo "Android is still sending broadcasts. Checking launcher readiness directly."
fi
timeout 35s adb shell am start -W -a android.intent.action.MAIN -c android.intent.category.HOME |
  grep 'Status: ok'
wait_for_home
timeout 20s adb shell pm path android | grep '^package:'
adb shell wm size | grep '1080x2280'
adb shell wm density | grep '420'
abis="$(adb shell getprop ro.product.cpu.abilist | tr -d '\r')"
echo "Device ABIs: $abis"
function check_launch() {
  local name="$1"
  local version="$2"
  echo "Cold launch: $name ($version)"
  adb shell am start -W -S -n "$app/com.inhousesoftware.photos.MainActivity" | tee "$output/$name.txt"
  if [[ "$name" == previous ]] && grep -q 'Status: timeout' "$output/$name.txt"; then
    # The original APK is immutable. Keep the baseline timeout and retry
    # only a live, crash-free previous process, never the candidate.
    mv "$output/$name.txt" "$output/$name-timeout.txt"
    adb logcat -b crash -d > "$output/$name-first-crashes.txt"
    if grep -Fq "Process: $app," "$output/$name-first-crashes.txt"; then
      cat "$output/$name-first-crashes.txt"
      exit 1
    fi
    adb shell pidof "$app"
    adb exec-out screencap -p > "$output/$name-timeout.png"
    echo "::warning::Previous release timed out on first ARM translation. Retrying that baseline once."
    adb shell am start -W -S -n "$app/com.inhousesoftware.photos.MainActivity" | tee "$output/$name.txt"
  fi
  grep -q 'Status: ok' "$output/$name.txt"
  adb exec-out screencap -p > "$output/$name-launch.png"
  sleep 4
  adb exec-out screencap -p > "$output/$name-visible.png"
  window_focus | tee "$output/$name-focus.txt"
  grep -F "$app/" "$output/$name-focus.txt"
  adb logcat -b crash -d > "$output/$name-crashes.txt"
  if grep -Fq "Process: $app," "$output/$name-crashes.txt"; then
    cat "$output/$name-crashes.txt"
    exit 1
  fi
  adb shell pidof "$app"
  adb shell am force-stop "$app"
  java -cp "$RUNNER_TEMP" CheckLaunch "$output/$name-launch.png" "$output/$name-visible.png"
}

# When the virtual device supports ARM translation, launch the exact signed
# product first. Only an x64 debug build is used for the synthetic test suite.
if [[ "$abis" == *arm64-v8a* ]]; then
  app=com.inhousesoftware.photos
  python3 - "$RUNNER_TEMP" <<'PY'
import hashlib, json, pathlib, re, subprocess, sys
catalogue = json.load(open("updates/A.json"))
manifest = json.load(open("android-update.json"))
previous = catalogue["releases"][1]
assert catalogue["latest"]["apkSha256"] == manifest["sha256"]
assert previous["versionCode"] < manifest["versionCode"]
assert re.fullmatch(r"https://github\.com/miguelcoxcaballero/Inhouse-Photos/releases/download/v\d+\.\d+\.\d+-[ab]/Inhouse-Photos\.apk", previous["apkUrl"])
apk = pathlib.Path(sys.argv[1]) / "before.apk"
subprocess.run(["curl", "-fsSL", "--proto", "=https", "--retry", "3", "-o", str(apk), previous["apkUrl"]], check=True)
assert hashlib.sha256(apk.read_bytes()).hexdigest() == previous["apkSha256"]
print("Testing signed upgrade", previous["version"], "->", manifest["version"])
PY
  expected=$(python3 -c 'import json; print(json.load(open("android-update.json"))["sha256"])')
  echo "$expected  Inhouse-Photos.apk" | sha256sum --check -
  adb install "$RUNNER_TEMP/before.apk"
  check_launch previous "$(python3 -c 'import json; print(json.load(open("updates/A.json"))["releases"][1]["version"])')"
  uid_before=$(adb shell pm list packages -U "$app")
  test -n "$uid_before"
  adb install -r Inhouse-Photos.apk
  test "$(adb shell pm list packages -U "$app")" = "$uid_before"
  version=$(python3 -c 'import json; print(json.load(open("android-update.json"))["version"])')
  adb shell dumpsys package "$app" > "$RUNNER_TEMP/app.txt"
  grep -F "versionName=$version" "$RUNNER_TEMP/app.txt"
  check_launch upgrade "$version"
  check_launch relaunch "$version"
fi

# Check the native x64 app before connecting the integration-test VM.
# The synthetic suite has a different package and key from the release.
adb install mobile/build/app/outputs/flutter-apk/app-debug.apk
app=com.inhousesoftware.photos.debug
check_launch debug x64
cd mobile
for scenario in dense_grid_flicker dense_grid_scrollback dense_grid_perf; do
  echo "::group::$scenario"
  adb logcat -c
  if ! flutter test --no-pub -d "$ANDROID_SERIAL" -r expanded "integration_test/${scenario}_test.dart" \
    2>&1 | tee "$output/$scenario.log"; then
    # The disposable emulator contains no credentials or personal photos.
    # Record process failures without dumping the entire device log.
    adb logcat -b crash -d > "$output/$scenario-crashes.txt"
    adb logcat -d -s ActivityManager:I AndroidRuntime:E flutter:E FlutterJNI:E \
      | grep -E 'Fatal|Exception|Killing |Process .*died|com.inhousesoftware.photos.debug|Error:' \
      | tail -50 | tee "$output/$scenario-process.txt" || true
    exit 1
  fi
  echo "::endgroup::"
done
echo "Measurements are emulator debug diagnostics, not production phone frame rates."
