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

STAGE="$(mktemp -d "${TMPDIR:-/tmp}/openra2-stage.XXXXXX")"
trap 'rm -rf "$STAGE"' EXIT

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
  python3 - "$RUNTIME/mods/$mod_id/mod.yaml" "$VERSION" <<'PY'
import sys
p, ver = sys.argv[1], sys.argv[2]
txt = open(p, encoding='utf-8').read()
txt = txt.replace('Version: {DEV_VERSION}', f'Version: {ver}')
txt = txt.replace('{DEV_VERSION}: User', f'{ver}: User')
open(p, 'w', encoding='utf-8', newline='\n').write(txt)
PY
done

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
python3 "$REPO_ROOT/packaging/verify-zero-ea.py" --root "$RUNTIME" --manifest "$REPO_ROOT/packaging/asset-manifest.json"

ARCHIVE="$OUT_ROOT/${BUNDLE_NAME}.tar.gz"
tar -czf "$ARCHIVE" -C "$STAGE" "$BUNDLE_NAME"
echo "SUCCESS: Built $ARCHIVE"
