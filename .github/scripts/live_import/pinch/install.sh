#!/usr/bin/env bash
# Build an Android framework UI test against itself, without requesting any permissions.
set -euo pipefail
[[ "$GITHUB_ACTIONS" == true && "$ANDROID_SERIAL" == emulator-5554 ]]
[[ "$(adb shell getprop ro.kernel.qemu | tr -d '\r')" == 1 ]]
source_dir=$(cd "$(dirname "$0")" && pwd)
tools="$ANDROID_HOME/build-tools/36.0.0"
platform="$ANDROID_HOME/platforms/android-36/android.jar"
work=$(mktemp -d "$RUNNER_TEMP/gesture.XXXXXX")
cd "$work"
mkdir classes dex
javac -encoding UTF-8 --release 17 -cp "$platform" -d classes "$source_dir/Pinch.java"
"$tools/d8" --min-api 28 --lib "$platform" --output dex classes/org/example/photosfixture/*.class
"$tools/aapt2" link -I "$platform" -o unaligned.apk --manifest "$source_dir/AndroidManifest.xml"
(cd dex && zip -q ../unaligned.apk classes.dex)
"$tools/zipalign" -f 4 unaligned.apk aligned.apk
keytool -genkeypair -keystore debug.jks -alias androiddebugkey -keyalg RSA -keysize 2048 \
    -storepass android -keypass android -dname 'CN=Disposable Android UI Test' -validity 1
"$tools/apksigner" sign --ks debug.jks --ks-pass pass:android --out fixture.apk aligned.apk
adb install -t fixture.apk
