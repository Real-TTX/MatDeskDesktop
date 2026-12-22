#!/bin/sh
# Packs a published QuickDesk (src/QuickDesk, self-contained for osx-arm64 or osx-x64) into QuickDesk.app inside a zip - the program Matgate and MatDesk hand out
# renamed (QuickDesk_<code>.app: the server's address and the invitation are in the name) - and CHECKS that renaming does what the plan says it does.
#
#   scripts/package-quickdesk-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Out: QuickDesk-macOS-<arch>.zip (made with ditto --keepParent, so the name hangs on the .app folder; Matgate renames the folder inside the zip).
#
# Signature: without an Apple Developer ID the app is signed ad hoc (Apple Silicon runs only signed code; the signature does not depend on the folder's name).
# QUICKDESK_SIGN_IDENTITY names a Developer ID instead (then also run notarization and staple the ticket, which this script does not do): the check below then
# demands that "spctl -a -vv" accepts the renamed app, too. Ad hoc, spctl says "rejected" (not notarized) - that is shown, not failed.
#
# The check (plan, step 6), on the zip as it comes out: unzip, rename QuickDesk.app to QuickDesk_<code>.app, "codesign --verify --deep --strict" must pass, "spctl -a -vv" is
# looked at, and the renamed program is started: its self test reads the address and the invitation from its own folder's name (QuickDesk.exe --self-test: "own name").
# Runs on macOS (iconutil, codesign, ditto, spctl).
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
identity="${QUICKDESK_SIGN_IDENTITY:--}"
major=$(sed -n 's:.*<MatDeskMajor>\(.*\)</MatDeskMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<MatDeskMinor>\(.*\)</MatDeskMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/QuickDesk.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/QuickDesk"

iconset="$work/QuickDesk.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/matdesk-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/matdesk-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/QuickDesk.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.quickdesk</string>
  <key>CFBundleName</key>
  <string>QuickDesk</string>
  <key>CFBundleDisplayName</key>
  <string>QuickDesk</string>
  <key>CFBundleExecutable</key>
  <string>QuickDesk</string>
  <key>CFBundleIconFile</key>
  <string>QuickDesk</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>QuickDesk ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
  <key>NSScreenCaptureUsageDescription</key>
  <string>QuickDesk zeigt Ihrem Support Ihren Bildschirm – erst, wenn Sie es erlaubt haben.</string>
  <key>NSAppleEventsUsageDescription</key>
  <string>QuickDesk lässt Ihren Support Maus und Tastatur bedienen – erst, wenn Sie es erlaubt haben.</string>
</dict>
</plist>
PLIST

# A UUID of its own, before signing: with the one of every .NET program macOS takes the app for another one and never asks for "Lokales Netzwerk" (Apple TN3179).
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/QuickDesk" "info.schmoldt.quickdesk/$rid"

codesign --force --deep --sign "$identity" "$app"
codesign --verify --deep --strict "$app"

# Zip with the app folder at its root: the name hangs on the folder, as the server expects it (it renames QuickDesk.app inside the zip).
rm -f "$out/QuickDesk-macOS-${arch}.zip"
ditto -c -k --keepParent "$app" "$out/QuickDesk-macOS-${arch}.zip"

# ---- the check: what the server does with the zip must leave a program that is still signed and still starts
check="$work/check"
mkdir -p "$check"
ditto -x -k "$out/QuickDesk-macOS-${arch}.zip" "$check"
code="eyJ2IjoxLCJ1IjoiaHR0cHM6Ly9kZXNrLmV4YW1wbGUuY29tIiwiaSI6Iks3UTIifQ"   # {"v":1,"u":"https://desk.example.com","i":"K7Q2"}
renamed="$check/QuickDesk_${code}.app"
mv "$check/QuickDesk.app" "$renamed"

echo "== codesign --verify --deep --strict (renamed)"
codesign --verify --deep --strict --verbose=2 "$renamed"

echo "== spctl -a -vv (renamed)"
if spctl -a -vv "$renamed"; then
  echo "spctl accepts the renamed app."
elif [ "$identity" = "-" ]; then
  echo "spctl does not accept it: ad hoc signed, not notarized (no Developer ID yet) - as expected, not a failure."
else
  echo "spctl rejects the renamed app although it is signed with a Developer ID."
  exit 1
fi

echo "== the renamed program reads its own name"
host_arch="$(uname -m)"
if [ "$host_arch" = "arm64" ] && [ "$arch" = "arm64" ] || { [ "$host_arch" = "x86_64" ] && [ "$arch" = "x64" ]; }; then
  report="$work/self-test.txt"
  "$renamed/Contents/MacOS/QuickDesk" --self-test "$report"
  cat "$report"
  grep -q "own name: https://desk.example.com/ K7Q2" "$report" || { echo "The renamed app did not read the address and the invitation from its folder's name."; exit 1; }
else
  echo "Not started: this machine is $host_arch, the app is $arch."
fi

rm -rf "$work"
ls -l "$out"
