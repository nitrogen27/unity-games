#!/bin/sh
set -eu
cd "$(dirname "$0")"
unity="${UNITY_APP:-$HOME/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app}"
bundle="${1:-../../Assets/Plugins/TwoRoomsDirect.bundle}"
mkdir -p "$bundle/Contents/MacOS"
xcrun clang++ -std=c++17 -arch arm64 -fobjc-arc -O3 -mmacosx-version-min=14.0 \
    -I"$unity/Contents/Resources/PluginAPI" -framework Foundation -framework Metal -bundle TwoRoomsDirect.mm \
    -o "$bundle/Contents/MacOS/TwoRoomsDirect"
cat > "$bundle/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>TwoRoomsDirect</string>
<key>CFBundleIdentifier</key><string>com.tworooms.direct</string>
<key>CFBundlePackageType</key><string>BNDL</string>
<key>CFBundleVersion</key><string>1</string>
</dict></plist>
PLIST
codesign --force --sign - "$bundle"
