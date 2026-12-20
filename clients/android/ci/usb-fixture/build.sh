#!/usr/bin/env bash
# No real device. Build a separate, ephemeral peer for test instrumentation only.
set -euo pipefail
test "$GITHUB_ACTIONS" = true
test "$ANDROID_SERIAL" = emulator-5554
b="$ANDROID_HOME/build-tools/35.0.0"
sdk="$ANDROID_HOME/platforms/android-35/android.jar"
if [ ! -s "$sdk" ]; then "$ANDROID_HOME/cmdline-tools/latest/bin/sdkmanager" --install "platforms;android-35"; fi
src=clients/android/ci/usb-fixture
tmp="$RUNNER_TEMP/local-test-peer"
mkdir -p "$tmp/classes" "$tmp/dex"
javac --release 8 -classpath "$sdk" -d "$tmp/classes" "$src/Peer.java"
"$b/d8" --lib "$sdk" --min-api 26 --output "$tmp/dex" "$tmp/classes"/com/padscreen/usbfixture/*.class
"$b/aapt" package -f -M "$src/AndroidManifest.xml" -I "$sdk" -F "$tmp/app.apk"
zip -j "$tmp/app.apk" "$tmp/dex/classes.dex"
"$b/zipalign" -f 4 "$tmp/app.apk" "$tmp/aligned.apk"
export TEMP_PASS="$(openssl rand -hex 16)"
keytool -genkeypair -keystore "$tmp/local.p12" -storetype pkcs12 -alias fixture -storepass:env TEMP_PASS -keypass:env TEMP_PASS -keyalg RSA -validity 2 -dname "CN=Emulator Test Only"
"$b/apksigner" sign --ks "$tmp/local.p12" --ks-pass env:TEMP_PASS --out "$tmp/peer.apk" "$tmp/aligned.apk"
"$b/apksigner" verify "$tmp/peer.apk"
