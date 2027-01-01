#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-1.0.23}"
RID="${2:-linux-x64}"
OUTPUT_DIR="${3:-dist}"

case "$RID" in
  linux-x64|osx-arm64|osx-x64) ;;
  *)
    echo "Unsupported runtime identifier: $RID (expected linux-x64, osx-arm64, or osx-x64)" >&2
    exit 1
    ;;
esac

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
if [[ "$OUTPUT_DIR" = /* ]]; then
  OUT_ROOT="$OUTPUT_DIR"
else
  OUT_ROOT="$REPO_ROOT/$OUTPUT_DIR"
fi
mkdir -p "$OUT_ROOT"

if command -v python3 >/dev/null 2>&1 && python3 -c "import sys" >/dev/null 2>&1; then
  PYTHON_BIN="python3"
elif command -v python >/dev/null 2>&1 && python -c "import sys" >/dev/null 2>&1; then
  PYTHON_BIN="python"
else
  echo "Python 3 is required to package OpenRA2." >&2
  exit 1
fi

STAGE="$(mktemp -d "${TMPDIR:-/tmp}/openra2-stage.XXXXXX")"
KEYCHAIN_PATH=""
cleanup() {
  if [[ -n "$KEYCHAIN_PATH" && -f "$KEYCHAIN_PATH" ]]; then
    security delete-keychain "$KEYCHAIN_PATH" >/dev/null 2>&1 || true
  fi
  rm -rf "$STAGE"
}
trap cleanup EXIT

BUNDLE_NAME="OpenRA2-${VERSION}-${RID}"
RUNTIME="$STAGE/$BUNDLE_NAME"
UTILITY_PUB="$STAGE/utility-pub"
ASSETGEN_PUB="$STAGE/assetgen-pub"
LAUNCHER_PUB="$STAGE/launcher-pub"

mkdir -p "$RUNTIME/mods"

echo "Building OpenRA2 $VERSION ($RID, .NET 10 self-contained, Zero-EA)..."
COMMON_OPTS=(
  -c Release
  -r "$RID"
  --self-contained true
  "-p:TargetPlatform=$RID"
  -p:PublishSingleFile=false
  -p:PublishTrimmed=false
  -p:DebugType=None
  -p:DebugSymbols=false
  "-p:Version=$VERSION"
  --nologo
)

pushd "$REPO_ROOT" >/dev/null
echo "  [1/4] Publishing OpenRA2 (engine + RA2 mod assemblies)..."
dotnet publish engine/OpenRA.Launcher/OpenRA.Launcher.csproj \
  -o "$RUNTIME" \
  -p:BundleRA2Runtime=true \
  -p:LauncherName=OpenRA2 \
  "${COMMON_OPTS[@]}"

echo "  [2/4] Publishing OpenRA.Utility..."
dotnet publish engine/OpenRA.Utility/OpenRA.Utility.csproj \
  -o "$UTILITY_PUB" \
  -p:BundleRA2Runtime=true \
  "${COMMON_OPTS[@]}"

echo "  [3/4] Publishing OpenRA.AssetGenerator..."
dotnet publish OpenRA.AssetGenerator/OpenRA.AssetGenerator.csproj \
  -o "$ASSETGEN_PUB" \
  "${COMMON_OPTS[@]}"

echo "  [4/4] Publishing RA2Launcher..."
dotnet publish OpenRA.RA2Launcher/OpenRA.RA2Launcher.csproj \
  -o "$LAUNCHER_PUB" \
  "${COMMON_OPTS[@]}"
popd >/dev/null

merge_pub() {
  local src="$1"
  local prefix_regex="$2"
  (
    cd "$src"
    while IFS= read -r -d '' rel; do
      rel="${rel#./}"
      local dst="$RUNTIME/$rel"
      if [[ "$rel" =~ $prefix_regex ]] || [[ ! -e "$dst" ]]; then
        mkdir -p "$(dirname "$dst")"
        cp -f "$src/$rel" "$dst"
      fi
    done < <(find . -type f -print0)
  )
}

merge_pub "$UTILITY_PUB" '^OpenRA\.Utility(\.|$)'
merge_pub "$ASSETGEN_PUB" '^OpenRA\.AssetGenerator(\.|$)'
merge_pub "$LAUNCHER_PUB" '^(RA2Launcher(\.|$)|Assets/)'

# Copy engine shared mods & assets.
for name in common modcontent; do
  mkdir -p "$RUNTIME/mods/$name"
  cp -R "$REPO_ROOT/engine/mods/$name/." "$RUNTIME/mods/$name/"
done
if [[ -d "$REPO_ROOT/mods/common" ]]; then
  mkdir -p "$RUNTIME/mods/common"
  cp -R "$REPO_ROOT/mods/common/." "$RUNTIME/mods/common/"
fi
cp -R "$REPO_ROOT/engine/glsl" "$RUNTIME/glsl"
for f in VERSION AUTHORS COPYING "global mix database.dat"; do
  cp -f "$REPO_ROOT/engine/$f" "$RUNTIME/$f"
done
if [[ -f "$REPO_ROOT/engine/IP2LOCATION-LITE-DB1.IPV6.BIN.ZIP" ]]; then
  cp -f "$REPO_ROOT/engine/IP2LOCATION-LITE-DB1.IPV6.BIN.ZIP" "$RUNTIME/IP2LOCATION-LITE-DB1.IPV6.BIN.ZIP"
fi
cp -f "$REPO_ROOT/LICENSE" "$RUNTIME/MOD-LICENSE"
cp -f "$REPO_ROOT/BRANDING.md" "$RUNTIME/BRANDING.md"
cp -f "$REPO_ROOT/packaging/windows/CONTENT_IMPORT.txt" "$RUNTIME/CONTENT_IMPORT.txt"

# Copy clean Zero-EA mods/ra2 and mods/yr and stamp release version.
for mod_id in ra2 yr; do
  mkdir -p "$RUNTIME/mods/$mod_id"
  cp -R "$REPO_ROOT/mods/$mod_id/." "$RUNTIME/mods/$mod_id/"
  rm -rf "$RUNTIME/mods/$mod_id/bin" "$RUNTIME/mods/$mod_id/obj" "$RUNTIME/mods/$mod_id/.git"
  rm -f "$RUNTIME/mods/$mod_id/OpenRA.Mods.RA2.dll"
  find "$RUNTIME/mods/$mod_id" -type f \( -name '*.yrm' -o -name '*.mpr' \) -delete
  "$PYTHON_BIN" - "$RUNTIME/mods/$mod_id/mod.yaml" "$VERSION" <<'PY'
import sys
p, ver = sys.argv[1], sys.argv[2]
txt = open(p, encoding='utf-8').read()
txt = txt.replace('Version: {DEV_VERSION}', f'Version: {ver}')
open(p, 'w', encoding='utf-8', newline='\n').write(txt)
PY
done

# Lock DeveloperMode off and hidden in packaged release builds (dev source stays unlocked).
"$PYTHON_BIN" - "$RUNTIME/mods/ra2/rules/player.yaml" "$RUNTIME/mods/ra2/rules/campaign-rules.yaml" <<'PY'
import re, sys
pattern = re.compile(r"(?m)(^\tDeveloperMode:\r?\n)(?:\t\tCheckbox(?:Enabled|Locked|Visible):[^\r\n]*\r?\n)+")
verify = re.compile(r"(?m)^\tDeveloperMode:\r?\n\t\tCheckboxEnabled: false\r?\n\t\tCheckboxLocked: true\r?\n\t\tCheckboxVisible: false\r?$")
for p in sys.argv[1:]:
    txt = open(p, encoding='utf-8').read()
    locked = pattern.sub(r"\1\t\tCheckboxEnabled: false\n\t\tCheckboxLocked: true\n\t\tCheckboxVisible: false\n", txt)
    if not verify.search(locked):
        raise SystemExit(f"Failed to lock DeveloperMode in staged release file: {p}")
    open(p, 'w', encoding='utf-8', newline='\n').write(locked)
PY

# Strip any debug symbols or stale settings.
find "$RUNTIME" -type f \( -name '*.pdb' -o -name '*.bak' -o -name '*.cs' -o -name '*.csproj' \) -delete
rm -f "$RUNTIME/Assets/ra2-bg.jpg" "$RUNTIME/Assets/yr-bg.jpg" "$RUNTIME/launcher-settings.json"

# Ensure executables are marked executable and provide a friendly launch script.
chmod +x "$RUNTIME/OpenRA2" "$RUNTIME/RA2Launcher" "$RUNTIME/OpenRA.Utility" "$RUNTIME/OpenRA.AssetGenerator"

cat > "$RUNTIME/play-openra2.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
exec "$DIR/RA2Launcher" "$@"
EOF
chmod +x "$RUNTIME/play-openra2.sh"

# Verify required files exist.
for req in OpenRA2 RA2Launcher OpenRA.Utility OpenRA.AssetGenerator OpenRA.Game.dll OpenRA.Mods.Common.dll OpenRA.Mods.Cnc.dll OpenRA.Mods.RA2.dll OpenRA.Platforms.Default.dll Assets/openra2-icon.png Assets/Fonts/Jura-Medium.ttf CONTENT_IMPORT.txt; do
  if [[ ! -f "$RUNTIME/$req" ]]; then
    echo "Missing required staged runtime file: $req" >&2
    exit 1
  fi
done

echo "Running Zero-EA verifier against staged runtime..."
"$PYTHON_BIN" "$REPO_ROOT/packaging/verify-zero-ea.py" --root "$RUNTIME" --manifest "$REPO_ROOT/packaging/asset-manifest.json"

ARCHIVE="$OUT_ROOT/${BUNDLE_NAME}.tar.gz"
tar -czf "$ARCHIVE" -C "$STAGE" "$BUNDLE_NAME"
echo "SUCCESS: Built $ARCHIVE"

HOST_OS="$(uname -s)"

# Build native Linux AppImage when packaging linux-x64 on a Linux host.
if [[ "$RID" == "linux-x64" && "$HOST_OS" == "Linux" && "${BUILD_APPIMAGE:-1}" == "1" ]]; then
  echo "Building Linux AppImage..."
  APPDIR="$STAGE/OpenRA2.AppDir"
  mkdir -p "$APPDIR/usr/lib/openra2" "$APPDIR/usr/share/applications" "$APPDIR/usr/share/icons/hicolor/256x256/apps"
  cp -a "$RUNTIME/." "$APPDIR/usr/lib/openra2/"

  cat > "$APPDIR/AppRun" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export LD_LIBRARY_PATH="$HERE/usr/lib/openra2${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
exec "$HERE/usr/lib/openra2/RA2Launcher" "$@"
EOF
  chmod +x "$APPDIR/AppRun"

  cat > "$APPDIR/openra2.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Version=1.0
Name=OpenRA2
Comment=Open-source Red Alert 2 and Yuri's Revenge on OpenRA
Exec=AppRun %U
Icon=openra2
Terminal=false
Categories=Game;StrategyGame;
StartupWMClass=RA2Launcher
EOF
  cp -f "$APPDIR/openra2.desktop" "$APPDIR/usr/share/applications/openra2.desktop"

  ICON_SRC="$REPO_ROOT/OpenRA.RA2Launcher/Assets/openra2-icon.png"
  cp -f "$ICON_SRC" "$APPDIR/openra2.png"
  cp -f "$ICON_SRC" "$APPDIR/.DirIcon"
  cp -f "$ICON_SRC" "$APPDIR/usr/share/icons/hicolor/256x256/apps/openra2.png"

  APPIMAGETOOL=""
  if command -v appimagetool >/dev/null 2>&1; then
    APPIMAGETOOL="$(command -v appimagetool)"
  else
    APPIMAGETOOL="$STAGE/appimagetool-x86_64.AppImage"
    curl -fsSL -o "$APPIMAGETOOL" \
      "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage"
    chmod +x "$APPIMAGETOOL"
  fi

  APPIMAGE_OUT="$OUT_ROOT/${BUNDLE_NAME}.AppImage"
  APPIMAGE_EXTRACT_AND_RUN=1 ARCH=x86_64 "$APPIMAGETOOL" --no-appstream "$APPDIR" "$APPIMAGE_OUT"
  chmod +x "$APPIMAGE_OUT"
  echo "SUCCESS: Built $APPIMAGE_OUT"
fi

# Build native macOS .app bundle + .dmg when packaging osx-* on a macOS host.
if [[ ( "$RID" == "osx-arm64" || "$RID" == "osx-x64" ) && "$HOST_OS" == "Darwin" && "${BUILD_DMG:-1}" == "1" ]]; then
  echo "Building macOS .app bundle and DMG ($RID)..."
  DMG_ROOT="$STAGE/dmg-root"
  APP_BUNDLE="$DMG_ROOT/OpenRA2.app"
  APP_MACOS="$APP_BUNDLE/Contents/MacOS"
  APP_RESOURCES="$APP_BUNDLE/Contents/Resources"
  mkdir -p "$APP_MACOS" "$APP_RESOURCES"

  cp -a "$RUNTIME/." "$APP_MACOS/"
  printf 'APPL????' > "$APP_BUNDLE/Contents/PkgInfo"

  cat > "$APP_BUNDLE/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleDisplayName</key>
  <string>OpenRA2</string>
  <key>CFBundleExecutable</key>
  <string>RA2Launcher</string>
  <key>CFBundleIconFile</key>
  <string>openra2</string>
  <key>CFBundleIdentifier</key>
  <string>com.openra2.launcher</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>OpenRA2</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${VERSION}</string>
  <key>CFBundleVersion</key>
  <string>${VERSION}</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.strategy-games</string>
  <key>LSMinimumSystemVersion</key>
  <string>12.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF

  # Generate openra2.icns from the launcher PNG icon using built-in sips + iconutil.
  ICONSET="$STAGE/openra2.iconset"
  ICON_SRC="$REPO_ROOT/OpenRA.RA2Launcher/Assets/openra2-icon.png"
  mkdir -p "$ICONSET"
  for sz in 16 32 128 256 512; do
    sips -z "$sz" "$sz" "$ICON_SRC" --out "$ICONSET/icon_${sz}x${sz}.png" >/dev/null
    sz2=$((sz * 2))
    sips -z "$sz2" "$sz2" "$ICON_SRC" --out "$ICONSET/icon_${sz}x${sz}@2x.png" >/dev/null
  done
  iconutil -c icns "$ICONSET" -o "$APP_RESOURCES/openra2.icns"

  # Code-sign the app bundle (Developer ID if configured; otherwise ad-hoc so Apple Silicon runs cleanly).
  if [[ -n "${MACOS_DEVELOPER_IDENTITY:-}" ]]; then
    if [[ -n "${MACOS_DEVELOPER_CERTIFICATE_BASE64:-}" && -n "${MACOS_DEVELOPER_CERTIFICATE_PASSWORD:-}" ]]; then
      echo "Importing macOS Developer ID signing certificate..."
      KEYCHAIN_PATH="$STAGE/openra2-sign.keychain-db"
      CERT_P12="$STAGE/cert.p12"
      printf '%s' "$MACOS_DEVELOPER_CERTIFICATE_BASE64" | base64 --decode > "$CERT_P12"
      security create-keychain -p "openra2-ci" "$KEYCHAIN_PATH"
      security set-keychain-settings -lut 21600 "$KEYCHAIN_PATH"
      security unlock-keychain -p "openra2-ci" "$KEYCHAIN_PATH"
      security import "$CERT_P12" -P "$MACOS_DEVELOPER_CERTIFICATE_PASSWORD" -A -t cert -f pkcs12 -k "$KEYCHAIN_PATH"
      security list-keychains -d user -s "$KEYCHAIN_PATH" login.keychain-db
      security set-key-partition-list -S apple-tool:,apple:,codesign: -s -k "openra2-ci" "$KEYCHAIN_PATH"
      rm -f "$CERT_P12"
    fi
    codesign --force --deep --options runtime --timestamp --sign "$MACOS_DEVELOPER_IDENTITY" "$APP_BUNDLE"
  else
    codesign --force --deep --sign - "$APP_BUNDLE"
  fi

  ln -s /Applications "$DMG_ROOT/Applications"
  DMG_OUT="$OUT_ROOT/${BUNDLE_NAME}.dmg"
  rm -f "$DMG_OUT"
  hdiutil create -volname "OpenRA2 ${VERSION}" -srcfolder "$DMG_ROOT" -ov -format UDZO "$DMG_OUT"

  if [[ -n "${MACOS_DEVELOPER_IDENTITY:-}" ]]; then
    codesign --force --timestamp --sign "$MACOS_DEVELOPER_IDENTITY" "$DMG_OUT"
    if [[ -n "${MACOS_NOTARY_APPLE_ID:-}" && -n "${MACOS_NOTARY_TEAM_ID:-}" && -n "${MACOS_NOTARY_PASSWORD:-}" ]]; then
      echo "Submitting DMG for Apple notarization..."
      xcrun notarytool submit "$DMG_OUT" \
        --apple-id "$MACOS_NOTARY_APPLE_ID" \
        --team-id "$MACOS_NOTARY_TEAM_ID" \
        --password "$MACOS_NOTARY_PASSWORD" \
        --wait
      xcrun stapler staple "$DMG_OUT"
    fi
  fi

  echo "SUCCESS: Built $DMG_OUT"
fi
