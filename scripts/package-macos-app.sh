#!/usr/bin/env bash
set -euo pipefail

# Build, bundle, sign, and optionally install CADViewer.app for macOS ARM64.
# Usage: ./scripts/package-macos-app.sh [--install] [--rebuild-native]

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
INSTALL=0
REBUILD_NATIVE=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --install)
      INSTALL=1
      shift
      ;;
    --rebuild-native)
      REBUILD_NATIVE=1
      shift
      ;;
    -h|--help)
      echo "Usage: $0 [--install] [--rebuild-native]"
      exit 0
      ;;
    *)
      echo "Unknown option: $1" >&2
      exit 2
      ;;
  esac
done

NATIVE_LIB="$REPO_ROOT/src/CADViewer.Kernel/runtimes/osx-arm64/native/libcadkernel.dylib"
if [[ "$REBUILD_NATIVE" -eq 1 || ! -f "$NATIVE_LIB" ]]; then
  echo "==> Building native OCCT kernel (macos-arm64)..."
  (cd "$REPO_ROOT/native" && cmake --preset macos-arm64 && cmake --build --preset macos-arm64)
fi

PUBLISH_DIR="$REPO_ROOT/out/macos-arm64/publish"
APP_BUNDLE="$REPO_ROOT/out/macos-arm64/CADViewer.app"

echo "==> Publishing self-contained macOS ARM64 release..."
rm -rf "$PUBLISH_DIR" "$APP_BUNDLE"
AVALONIA_TELEMETRY_OPTOUT=1 dotnet publish "$REPO_ROOT/src/CADViewer.App/CADViewer.App.csproj" \
  -c Release -r osx-arm64 --self-contained true \
  -o "$PUBLISH_DIR"

echo "==> Assembling $APP_BUNDLE..."
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources/samples"
rsync -a --exclude='*.pdb' "$PUBLISH_DIR/" "$APP_BUNDLE/Contents/MacOS/"

if [[ -f "$REPO_ROOT/samples/demo_block_with_hole.step" ]]; then
  cp "$REPO_ROOT/samples/demo_block_with_hole.step" "$APP_BUNDLE/Contents/Resources/samples/"
fi

cat > "$APP_BUNDLE/Contents/Info.plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key>
  <string>CADViewer</string>
  <key>CFBundleDisplayName</key>
  <string>CADViewer</string>
  <key>CFBundleIdentifier</key>
  <string>top.sornoa.cadviewer</string>
  <key>CFBundleVersion</key>
  <string>1</string>
  <key>CFBundleShortVersionString</key>
  <string>0.2.0</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleExecutable</key>
  <string>CADViewer.App</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key>
      <string>STEP CAD Model</string>
      <key>CFBundleTypeRole</key>
      <string>Viewer</string>
      <key>CFBundleTypeExtensions</key>
      <array>
        <string>step</string>
        <string>stp</string>
        <string>STEP</string>
        <string>STP</string>
      </array>
    </dict>
  </array>
</dict>
</plist>
EOF

resolve_identity() {
  if [[ -n "${APPLE_SIGNING_IDENTITY:-}" ]]; then
    echo "$APPLE_SIGNING_IDENTITY"
    return
  fi
  local helper="/Users/sornoayan/.gemini/config/skills/macos-develop-skills/scripts/resolve-macos-signing.sh"
  if [[ -x "$helper" ]]; then
    "$helper"
    return
  fi
  local identities
  identities="$(security find-identity -v -p codesigning 2>/dev/null || true)"
  local found=""
  found="$(echo "$identities" | sed -n 's/.*"\(Developer ID Application:[^"]*\)".*/\1/p' | head -n 1)"
  if [[ -n "$found" ]]; then echo "$found"; return; fi
  found="$(echo "$identities" | sed -n 's/.*"\(Apple Development:[^"]*\)".*/\1/p' | head -n 1)"
  if [[ -n "$found" ]]; then echo "$found"; return; fi
  echo "-"
}

IDENTITY="$(resolve_identity)"
echo "==> Signing $APP_BUNDLE with identity: $IDENTITY"

SIGN_FLAGS=(--force --sign "$IDENTITY")
if [[ "$IDENTITY" == Developer\ ID\ Application:* ]]; then
  SIGN_FLAGS+=(--options runtime --timestamp)
else
  SIGN_FLAGS+=(--timestamp=none)
fi

# Sign all nested files inside Contents/MacOS (excluding main executable) so macOS codesign --deep --strict passes
while IFS= read -r -d '' item; do
  if [[ "$item" == "$APP_BUNDLE/Contents/MacOS/CADViewer.App" ]]; then
    continue
  fi
  codesign "${SIGN_FLAGS[@]}" "$item" >/dev/null 2>&1
done < <(find "$APP_BUNDLE/Contents/MacOS" -type f -print0)

# Sign outer .app bundle
codesign "${SIGN_FLAGS[@]}" "$APP_BUNDLE"

echo "==> Verifying signature seal..."
codesign --verify --deep --strict --verbose=2 "$APP_BUNDLE"
codesign -dvv "$APP_BUNDLE" 2>&1 | grep -E '^(Identifier=|Format=|Signature=|Authority=|TeamIdentifier=|Info\.plist=)' || true
codesign -dr - "$APP_BUNDLE"

if [[ "$INSTALL" -eq 1 ]]; then
  echo "==> Installing to /Applications/CADViewer.app..."
  pkill -x CADViewer.App || true
  sleep 0.3
  rm -rf /Applications/CADViewer.app
  ditto "$APP_BUNDLE" /Applications/CADViewer.app
  codesign --verify --deep --strict --verbose=2 /Applications/CADViewer.app >/dev/null
  echo "==> Installed successfully: /Applications/CADViewer.app"
fi
