#!/usr/bin/env bash
# A fresh emulator with no personal account, external library or upload target.
set -euo pipefail
: "${RUNNER_TEMP:?}" "${ANDROID_HOME:?}" "${ANDROID_AVD_HOME:?}"
export ANDROID_SERIAL=emulator-5554
output="$RUNNER_TEMP/gallery"
mkdir -p "$output"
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
adb shell settings put global window_animation_scale 0
adb shell settings put global transition_animation_scale 0
adb shell settings put global animator_duration_scale 0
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
  sleep .5
  adb exec-out screencap -p > "$output/$name-middle.png"
  sleep .4
  adb exec-out screencap -p > "$output/$name-localized.png"
  sleep .5
  adb exec-out screencap -p > "$output/$name-routed.png"
  sleep 8
  adb exec-out screencap -p > "$output/$name-visible.png"
  adb logcat -b crash -d > "$output/$name-crashes.txt"
  if grep -Fq "Process: $app," "$output/$name-crashes.txt"; then
    cat "$output/$name-crashes.txt"
    exit 1
  fi
  adb shell pidof "$app"
  adb shell am force-stop "$app"
  java .github/scripts/CheckLaunch.java "$output/$name-launch.png" "$output/$name-middle.png" \
    "$output/$name-localized.png" "$output/$name-routed.png" "$output/$name-visible.png" || launch_failed=1
}

# Inspect the actual edited APK before it is sent to release signing.
(cd mobile && flutter build apk --debug --target-platform android-x64 --build-number=7171 --build-name=3.1.113 --no-pub)
adb install mobile/build/app/outputs/flutter-apk/app-debug.apk
app=com.inhousesoftware.photos.debug
launch_failed=0
for n in 1 2 3 4; do
  check_launch "preview-$n" x64
done
test "$launch_failed" -eq 0

cd mobile
for scenario in dense_grid_flicker dense_grid_scrollback dense_grid_perf; do
  echo "::group::$scenario"
  flutter test --no-pub -d "$ANDROID_SERIAL" -r expanded "integration_test/${scenario}_test.dart" \
    2>&1 | tee "$output/$scenario.log"
  echo "::endgroup::"
done
echo "Measurements are emulator debug diagnostics, not production phone frame rates."
