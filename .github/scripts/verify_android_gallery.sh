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
abis="$(adb shell getprop ro.product.cpu.abilist | tr -d '\r')"
echo "Device ABIs: $abis"
# When the virtual device supports ARM translation, launch the exact signed
# product first. Only an x64 debug build is used for the synthetic test suite.
if [[ "$abis" == *arm64-v8a* ]]; then
  expected=$(python3 -c 'import json; print(json.load(open("android-update.json"))["sha256"])')
  echo "$expected  Inhouse-Photos.apk" | sha256sum --check -
  adb install Inhouse-Photos.apk
  app=com.inhousesoftware.photos
else
  (cd mobile && flutter build apk --debug --target-platform android-x64 --no-pub)
  adb install mobile/build/app/outputs/flutter-apk/app-debug.apk
  app=com.inhousesoftware.photos.debug
fi
adb shell am start -W -S -n "$app/com.inhousesoftware.photos.MainActivity" | tee "$output/launch.txt"
grep -q 'Status: ok' "$output/launch.txt"
adb exec-out screencap -p > "$output/launch.png"
sleep 4
adb exec-out screencap -p > "$output/first-window.png"
adb logcat -b crash -d > "$output/crashes.txt"
if grep -q "Process: $app," "$output/crashes.txt"; then
  cat "$output/crashes.txt"
  exit 1
fi
adb shell pidof "$app"
adb shell am force-stop "$app"
cd mobile
for scenario in dense_grid_flicker dense_grid_scrollback dense_grid_perf; do
  echo "::group::$scenario"
  flutter test --no-pub -d "$ANDROID_SERIAL" -r expanded "integration_test/${scenario}_test.dart" \
    2>&1 | tee "$output/$scenario.log"
  echo "::endgroup::"
done
echo "Measurements are emulator debug diagnostics, not production phone frame rates."
