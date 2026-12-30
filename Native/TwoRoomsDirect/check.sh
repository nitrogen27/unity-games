#!/bin/sh
set -eu
cd "$(dirname "$0")"
unity="${UNITY_APP:-$HOME/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app}"
out=$(mktemp -d)
xcrun clang++ -std=c++17 -arch arm64 -fobjc-arc -O2 -mmacosx-version-min=14.0 \
    -I"$unity/Contents/Resources/PluginAPI" -framework Foundation -framework Metal check.mm -o "$out/check"
"$out/check"
