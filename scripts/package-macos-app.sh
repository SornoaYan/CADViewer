#!/usr/bin/env bash
set -euo pipefail

# Build, bundle (self-contained with OCCT Frameworks), sign, and optionally zip or install CADViewer.app for macOS ARM64.
# Usage: ./scripts/package-macos-app.sh [--install] [--rebuild-native] [--version <ver>] [--zip <output.zip>]

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
INSTALL=0
REBUILD_NATIVE=0
VERSION="0.5.0"
ZIP_PATH=""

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
    --version)
      VERSION="${2:-0.3.0}"
      shift 2
      ;;
    --zip)
      ZIP_PATH="${2:-}"
      shift 2
      ;;
    -h|--help)
      echo "Usage: $0 [--install] [--rebuild-native] [--version <ver>] [--zip <output.zip>]"
      exit 0
      ;;
    *)
      echo "Unknown option: $1" >&2
      exit 2
      ;;
  esac
done

SHORT_VERSION="${VERSION#v}"
NATIVE_LIB="$REPO_ROOT/src/CADViewer.Kernel/runtimes/osx-arm64/native/libcadkernel.dylib"
if [[ "$REBUILD_NATIVE" -eq 1 || ! -f "$NATIVE_LIB" ]]; then
  echo "==> Building native OCCT kernel (macos-arm64)..."
  (cd "$REPO_ROOT/native" && cmake --preset macos-arm64 && cmake --build --preset macos-arm64)
fi

PUBLISH_DIR="$REPO_ROOT/out/macos-arm64/publish"
APP_BUNDLE="$REPO_ROOT/out/macos-arm64/CADViewer.app"

echo "==> Publishing self-contained macOS ARM64 release ($SHORT_VERSION)..."
rm -rf "$PUBLISH_DIR" "$APP_BUNDLE"
AVALONIA_TELEMETRY_OPTOUT=1 dotnet publish "$REPO_ROOT/src/CADViewer.App/CADViewer.App.csproj" \
  -c Release -r osx-arm64 --self-contained true \
  -o "$PUBLISH_DIR"

echo "==> Assembling $APP_BUNDLE..."
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Frameworks" "$APP_BUNDLE/Contents/Resources"
rsync -a --exclude='*.pdb' "$PUBLISH_DIR/" "$APP_BUNDLE/Contents/MacOS/"

if [[ -f "$REPO_ROOT/src/CADViewer.App/Assets/AppIcon.icns" ]]; then
  cp "$REPO_ROOT/src/CADViewer.App/Assets/AppIcon.icns" "$APP_BUNDLE/Contents/Resources/AppIcon.icns"
fi

echo "==> Bundling transitive OCCT dylibs into Contents/Frameworks..."
python3 - "$APP_BUNDLE" <<'PYEOF'
import os, shutil, subprocess, sys
from collections import deque

app_bundle = sys.argv[1]
frameworks_dir = os.path.join(app_bundle, "Contents", "Frameworks")
cadkernel = os.path.join(app_bundle, "Contents", "MacOS", "runtimes", "osx-arm64", "native", "libcadkernel.dylib")

if not os.path.isfile(cadkernel):
    raise SystemExit(f"Missing {cadkernel}")

def otool_deps(path):
    out = subprocess.check_output(["otool", "-L", path], text=True)
    deps = []
    for line in out.splitlines()[1:]:
        dep = line.strip().split(" (compatibility", 1)[0].strip()
        if dep:
            deps.append(dep)
    return deps

def otool_rpaths(path):
    out = subprocess.check_output(["otool", "-l", path], text=True)
    rpaths = set()
    lines = out.splitlines()
    for i, line in enumerate(lines):
        if "cmd LC_RPATH" in line:
            for j in range(i + 1, min(i + 6, len(lines))):
                if "path " in lines[j]:
                    rpaths.add(lines[j].strip().split("path ", 1)[1].split(" (offset", 1)[0].strip())
                    break
    return rpaths

def is_external(dep):
    if dep.startswith(("/System/Library/", "/usr/lib/", "@rpath/", "@loader_path/", "@executable_path/")):
        return False
    return dep.startswith("/")

os.chmod(cadkernel, 0o755)
existing_rpaths = otool_rpaths(cadkernel)
for rp in ("@executable_path/../Frameworks", "@loader_path/../../../../Frameworks"):
    if rp not in existing_rpaths:
        subprocess.check_call(["install_name_tool", "-add_rpath", rp, cadkernel])

queue = deque([cadkernel])
bundled = {}

while queue:
    binary = queue.popleft()
    for dep in otool_deps(binary):
        if not is_external(dep):
            continue
        base = os.path.basename(dep)
        if base == os.path.basename(binary):
            continue
        dst = os.path.join(frameworks_dir, base)
        if base not in bundled:
            if not os.path.exists(dep):
                raise SystemExit(f"Dependency not found: {dep} (referenced by {binary})")
            shutil.copy2(os.path.realpath(dep), dst)
            os.chmod(dst, 0o644)
            subprocess.check_call(["install_name_tool", "-id", f"@rpath/{base}", dst])
            bundled[base] = dst
            queue.append(dst)
        subprocess.check_call(["install_name_tool", "-change", dep, f"@rpath/{base}", binary])

# Verify zero /opt/homebrew or /usr/local references remain
for check_bin in [cadkernel] + list(bundled.values()):
    for dep in otool_deps(check_bin):
        if dep.startswith(("/opt/homebrew/", "/usr/local/")):
            raise SystemExit(f"Unrewritten external dependency {dep} in {check_bin}")

print(f"Bundled {len(bundled)} native dylibs into Contents/Frameworks (0 external refs remaining).")
PYEOF

cat > "$APP_BUNDLE/Contents/Info.plist" <<EOF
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
  <string>${SHORT_VERSION}</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleExecutable</key>
  <string>CADViewer.App</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key>
      <string>STEP CAD Model</string>
      <key>CFBundleTypeIconFile</key>
      <string>AppIcon</string>
      <key>CFBundleTypeRole</key>
      <string>Viewer</string>
      <key>LSHandlerRank</key>
      <string>Default</string>
      <key>LSItemContentTypes</key>
      <array>
        <string>org.iso.step</string>
      </array>
      <key>CFBundleTypeExtensions</key>
      <array>
        <string>step</string>
        <string>stp</string>
        <string>STEP</string>
        <string>STP</string>
      </array>
    </dict>
    <dict>
      <key>CFBundleTypeName</key>
      <string>IGES CAD Model</string>
      <key>CFBundleTypeIconFile</key>
      <string>AppIcon</string>
      <key>CFBundleTypeRole</key>
      <string>Viewer</string>
      <key>LSHandlerRank</key>
      <string>Alternate</string>
      <key>LSItemContentTypes</key>
      <array>
        <string>com.iges.model</string>
      </array>
      <key>CFBundleTypeExtensions</key>
      <array>
        <string>igs</string>
        <string>iges</string>
        <string>IGS</string>
        <string>IGES</string>
      </array>
    </dict>
    <dict>
      <key>CFBundleTypeName</key>
      <string>OCCT B-Rep Model</string>
      <key>CFBundleTypeIconFile</key>
      <string>AppIcon</string>
      <key>CFBundleTypeRole</key>
      <string>Viewer</string>
      <key>LSHandlerRank</key>
      <string>Alternate</string>
      <key>LSItemContentTypes</key>
      <array>
        <string>org.opencascade.brep</string>
      </array>
      <key>CFBundleTypeExtensions</key>
      <array>
        <string>brep</string>
        <string>brp</string>
        <string>BREP</string>
        <string>BRP</string>
      </array>
    </dict>
    <dict>
      <key>CFBundleTypeName</key>
      <string>3D Mesh Model (STL / OBJ / glTF)</string>
      <key>CFBundleTypeIconFile</key>
      <string>AppIcon</string>
      <key>CFBundleTypeRole</key>
      <string>Viewer</string>
      <key>LSHandlerRank</key>
      <string>Alternate</string>
      <key>CFBundleTypeExtensions</key>
      <array>
        <string>stl</string>
        <string>STL</string>
        <string>obj</string>
        <string>OBJ</string>
        <string>gltf</string>
        <string>glb</string>
        <string>GLTF</string>
        <string>GLB</string>
      </array>
    </dict>
  </array>
  <key>UTImportedTypeDeclarations</key>
  <array>
    <dict>
      <key>UTTypeIdentifier</key>
      <string>org.iso.step</string>
      <key>UTTypeDescription</key>
      <string>STEP 3D CAD Model</string>
      <key>UTTypeConformsTo</key>
      <array>
        <string>public.data</string>
        <string>public.content</string>
        <string>public.3d-content</string>
      </array>
      <key>UTTypeTagSpecification</key>
      <dict>
        <key>public.filename-extension</key>
        <array>
          <string>step</string>
          <string>stp</string>
        </array>
        <key>public.mime-type</key>
        <array>
          <string>model/step</string>
          <string>application/step</string>
        </array>
      </dict>
    </dict>
    <dict>
      <key>UTTypeIdentifier</key>
      <string>com.iges.model</string>
      <key>UTTypeDescription</key>
      <string>IGES 3D CAD Model</string>
      <key>UTTypeConformsTo</key>
      <array>
        <string>public.data</string>
        <string>public.content</string>
        <string>public.3d-content</string>
      </array>
      <key>UTTypeTagSpecification</key>
      <dict>
        <key>public.filename-extension</key>
        <array>
          <string>igs</string>
          <string>iges</string>
        </array>
        <key>public.mime-type</key>
        <array>
          <string>model/iges</string>
        </array>
      </dict>
    </dict>
    <dict>
      <key>UTTypeIdentifier</key>
      <string>org.opencascade.brep</string>
      <key>UTTypeDescription</key>
      <string>OpenCASCADE B-Rep Model</string>
      <key>UTTypeConformsTo</key>
      <array>
        <string>public.data</string>
        <string>public.content</string>
        <string>public.3d-content</string>
      </array>
      <key>UTTypeTagSpecification</key>
      <dict>
        <key>public.filename-extension</key>
        <array>
          <string>brep</string>
          <string>brp</string>
        </array>
      </dict>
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

# 1. Sign all bundled Frameworks dylibs
while IFS= read -r -d '' item; do
  codesign "${SIGN_FLAGS[@]}" "$item" >/dev/null 2>&1
done < <(find "$APP_BUNDLE/Contents/Frameworks" -type f -print0)

# 2. Sign all nested files inside Contents/MacOS (excluding main executable)
while IFS= read -r -d '' item; do
  if [[ "$item" == "$APP_BUNDLE/Contents/MacOS/CADViewer.App" ]]; then
    continue
  fi
  codesign "${SIGN_FLAGS[@]}" "$item" >/dev/null 2>&1
done < <(find "$APP_BUNDLE/Contents/MacOS" -type f -print0)

# 3. Sign outer .app bundle
codesign "${SIGN_FLAGS[@]}" "$APP_BUNDLE"

echo "==> Verifying signature seal..."
codesign --verify --deep --strict --verbose=2 "$APP_BUNDLE" >/dev/null
codesign -dvv "$APP_BUNDLE" 2>&1 | grep -E '^(Identifier=|Format=|Signature=|Authority=|TeamIdentifier=|Info\.plist=)' || true
codesign -dr - "$APP_BUNDLE"

if [[ -n "$ZIP_PATH" ]]; then
  echo "==> Creating macOS release archive: $ZIP_PATH"
  mkdir -p "$(dirname "$ZIP_PATH")"
  rm -f "$ZIP_PATH"
  ditto -c -k --sequesterRsrc --keepParent "$APP_BUNDLE" "$ZIP_PATH"
  ls -lh "$ZIP_PATH"
fi

if [[ "$INSTALL" -eq 1 ]]; then
  echo "==> Installing to /Applications/CADViewer.app..."
  pkill -x CADViewer.App || true
  sleep 0.3
  rm -rf /Applications/CADViewer.app
  ditto "$APP_BUNDLE" /Applications/CADViewer.app
  codesign --verify --deep --strict --verbose=2 /Applications/CADViewer.app >/dev/null
  /System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f /Applications/CADViewer.app >/dev/null 2>&1 || true
  echo "==> Installed successfully: /Applications/CADViewer.app"
fi
