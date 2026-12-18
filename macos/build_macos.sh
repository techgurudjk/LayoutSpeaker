#!/bin/bash
set -euo pipefail

APP_NAME="LayoutSpeaker"
APP_BUNDLE="${APP_NAME}.app"
CONTENTS_DIR="${APP_BUNDLE}/Contents"
MACOS_DIR="${CONTENTS_DIR}/MacOS"
UNIVERSAL=false

if [[ "${1:-}" == "--universal" ]]; then
    UNIVERSAL=true
fi

echo "Building ${APP_BUNDLE}..."
rm -rf "${APP_BUNDLE}"
mkdir -p "${MACOS_DIR}"

FRAMEWORKS=(
    -framework Cocoa
    -framework Carbon
    -framework AVFoundation
    -framework ApplicationServices
)

if [[ "${UNIVERSAL}" == "true" ]]; then
    echo "Compiling universal binary (arm64 + x86_64)..."
    swiftc -O -target arm64-apple-macos12.0 LayoutSpeaker.swift "${FRAMEWORKS[@]}" -o "${MACOS_DIR}/${APP_NAME}_arm64"
    swiftc -O -target x86_64-apple-macos12.0 LayoutSpeaker.swift "${FRAMEWORKS[@]}" -o "${MACOS_DIR}/${APP_NAME}_x86_64"
    lipo -create "${MACOS_DIR}/${APP_NAME}_arm64" "${MACOS_DIR}/${APP_NAME}_x86_64" -output "${MACOS_DIR}/${APP_NAME}"
    rm -f "${MACOS_DIR}/${APP_NAME}_arm64" "${MACOS_DIR}/${APP_NAME}_x86_64"
else
    swiftc -O LayoutSpeaker.swift "${FRAMEWORKS[@]}" -o "${MACOS_DIR}/${APP_NAME}"
fi

cat > "${CONTENTS_DIR}/Info.plist" << 'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key>
    <string>LayoutSpeaker</string>
    <key>CFBundleIdentifier</key>
    <string>io.github.layoutspeaker.app</string>
    <key>CFBundleName</key>
    <string>LayoutSpeaker</string>
    <key>CFBundleVersion</key>
    <string>1.0.0</string>
    <key>CFBundleShortVersionString</key>
    <string>1.0.0</string>
    <key>LSMinimumSystemVersion</key>
    <string>12.0</string>
    <key>LSUIElement</key>
    <true/>
</dict>
</plist>
EOF

echo "Done: ${APP_BUNDLE}"
