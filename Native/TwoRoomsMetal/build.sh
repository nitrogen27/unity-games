#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
bundle="${1:-Assets/Plugins/TwoRoomsMetal.bundle}"
mkdir -p "$bundle/Contents/MacOS"
xcrun clang++ -std=c++17 -arch arm64 -fobjc-arc -O3 -mmacosx-version-min=14.0 \
    -framework Foundation -framework Metal -bundle Native/TwoRoomsMetal/TwoRoomsMetal.mm \
    -o "$bundle/Contents/MacOS/TwoRoomsMetal"
cat > "$bundle/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>TwoRoomsMetal</string>
<key>CFBundleIdentifier</key><string>com.tworooms.metal</string>
<key>CFBundlePackageType</key><string>BNDL</string>
<key>CFBundleVersion</key><string>1</string>
</dict></plist>
PLIST
codesign --force --sign - "$bundle"
