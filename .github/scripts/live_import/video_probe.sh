#!/usr/bin/env bash
# Build a permission-free VideoView for the synthetic clip, in the fresh AVD only.
set -euo pipefail
test "$GITHUB_REF" = refs/heads/qa/photos-takeout-video-os15-cpu
test "$ANDROID_SERIAL" = emulator-5554
test "$(adb shell getprop ro.kernel.qemu | tr -d '\r')" = 1
tools="$ANDROID_HOME/build-tools/36.0.0"
jar="$ANDROID_HOME/platforms/android-36/android.jar"
scratch=$(mktemp -d "$RUNNER_TEMP/player.XXXXXX")
mkdir -p "$scratch/res/raw" "$scratch/out"
cp "$1" "$scratch/res/raw/probe.mp4"
cd "$scratch"
cat > AndroidManifest.xml <<'EOF'
<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="test.inhouse.videoprobe">
    <uses-sdk android:minSdkVersion="28" android:targetSdkVersion="35"/>
    <application android:hardwareAccelerated="true" android:theme="@android:style/Theme.Material.NoActionBar">
        <activity android:name=".Viewer" android:exported="true"/>
    </application>
</manifest>
EOF
cat > Viewer.java <<'EOF'
package test.inhouse.videoprobe;
public final class Viewer extends android.app.Activity implements android.media.MediaPlayer.OnPreparedListener {
    @Override public void onPrepared(android.media.MediaPlayer player) {
        player.setLooping(true);
        player.start();
    }
    @Override public void onCreate(android.os.Bundle state) {
        super.onCreate(state);
        android.widget.VideoView view = new android.widget.VideoView(this);
        android.widget.FrameLayout layout = new android.widget.FrameLayout(this);
        layout.addView(view, new android.widget.FrameLayout.LayoutParams(-1,-1,android.view.Gravity.CENTER));
        setContentView(layout);
        view.setVideoURI(android.net.Uri.parse("android.resource://test.inhouse.videoprobe/raw/probe"));
        view.setOnPreparedListener(this);
        view.start();
    }
}
EOF
"$tools/aapt2" compile --dir res -o compiled.zip
"$tools/aapt2" link -I "$jar" --manifest AndroidManifest.xml -0 mp4 -o probe.apk compiled.zip
javac -source 8 -target 8 -bootclasspath "$jar" -d out Viewer.java
"$tools/d8" --min-api 28 --lib "$jar" --output . out/test/inhouse/videoprobe/Viewer.class
zip -q -0 probe.apk classes.dex
"$tools/zipalign" -f -p 4 probe.apk aligned.apk
keytool -genkeypair -keystore disposable.p12 -alias test -storepass emulator -keypass emulator -keyalg RSA -keysize 2048 -validity 1 -dname "CN=EmulatorOnly" >/dev/null 2>&1
"$tools/apksigner" sign --ks disposable.p12 --ks-pass pass:emulator --out local.apk aligned.apk
adb install local.apk
adb shell am start -W -n test.inhouse.videoprobe/.Viewer >/dev/null
