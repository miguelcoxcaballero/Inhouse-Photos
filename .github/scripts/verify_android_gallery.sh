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
[[ "$abis" == *arm64-v8a* ]]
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
bash .github/scripts/live_import/pinch/install.sh
adb install "$RUNNER_TEMP/before.apk"
python3 .github/scripts/live_import/check.py --batch --device
