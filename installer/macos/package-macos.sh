#!/usr/bin/env bash
set -euo pipefail

RID="${1:-osx-arm64}"
VERSION="${2:-12.0.0}"
MODE="${3:-dmg}"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
PUBLISH_DIR="${REPO_ROOT}/publish/folio-${RID}"
STAGE_DIR="${REPO_ROOT}/stage-macos-${RID}"
APP_BUNDLE="${STAGE_DIR}/Folio.app"
CONTENTS_DIR="${APP_BUNDLE}/Contents"
MACOS_DIR="${CONTENTS_DIR}/MacOS"
RESOURCES_DIR="${CONTENTS_DIR}/Resources"
ICONSET_DIR="${STAGE_DIR}/Folio.iconset"
DMG_STAGE="${STAGE_DIR}/dmg-root"
DIST_DIR="${REPO_ROOT}/dist"

echo "==> Publishing Folio (${RID}, v${VERSION})..."
rm -rf "${PUBLISH_DIR}" "${STAGE_DIR}"
mkdir -p "${MACOS_DIR}" "${RESOURCES_DIR}" "${DIST_DIR}"

# Publish self-contained single-file for managed assemblies while keeping native .dylibs
# (AvaloniaNative, SkiaSharp, HarfBuzzSharp, PDFium) unpacked beside Folio in Contents/MacOS/
# so every Mach-O binary signs cleanly with zero loose .dll subcomponents and zero temp extraction.
dotnet publish "${REPO_ROOT}/src/Folio.Desktop/Folio.Desktop.csproj" \
  -c Release \
  -r "${RID}" \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=false \
  -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  -o "${PUBLISH_DIR}"

cp -R "${PUBLISH_DIR}/." "${MACOS_DIR}/"
chmod +x "${MACOS_DIR}/Folio"
test -f "${MACOS_DIR}/Folio"
ls -lh "${MACOS_DIR}"

echo "==> Generating Retina macOS Folio.icns..."
SRC_ICON="${REPO_ROOT}/src/Folio.Desktop/Assets/folio.png"
mkdir -p "${ICONSET_DIR}"
sips -z 16 16     "${SRC_ICON}" --out "${ICONSET_DIR}/icon_16x16.png"      >/dev/null
sips -z 32 32     "${SRC_ICON}" --out "${ICONSET_DIR}/icon_16x16@2x.png"   >/dev/null
sips -z 32 32     "${SRC_ICON}" --out "${ICONSET_DIR}/icon_32x32.png"      >/dev/null
sips -z 64 64     "${SRC_ICON}" --out "${ICONSET_DIR}/icon_32x32@2x.png"   >/dev/null
sips -z 128 128   "${SRC_ICON}" --out "${ICONSET_DIR}/icon_128x128.png"    >/dev/null
sips -z 256 256   "${SRC_ICON}" --out "${ICONSET_DIR}/icon_128x128@2x.png" >/dev/null
sips -z 256 256   "${SRC_ICON}" --out "${ICONSET_DIR}/icon_256x256.png"    >/dev/null
sips -z 512 512   "${SRC_ICON}" --out "${ICONSET_DIR}/icon_256x256@2x.png" >/dev/null
sips -z 512 512   "${SRC_ICON}" --out "${ICONSET_DIR}/icon_512x512.png"    >/dev/null
sips -z 1024 1024 "${SRC_ICON}" --out "${ICONSET_DIR}/icon_512x512@2x.png" >/dev/null
iconutil -c icns "${ICONSET_DIR}" -o "${RESOURCES_DIR}/Folio.icns"
rm -rf "${ICONSET_DIR}"

echo "==> Writing Info.plist (version ${VERSION})..."
sed "s/__APP_VERSION__/${VERSION}/g" "${SCRIPT_DIR}/Info.plist" > "${CONTENTS_DIR}/Info.plist"
xattr -cr "${APP_BUNDLE}" 2>/dev/null || true

echo "==> Signing nested native libraries and Folio.app..."
if [ -n "${MACOS_CODESIGN_IDENTITY:-}" ]; then
  SIGN_ARGS=(--force --options runtime --timestamp --sign "${MACOS_CODESIGN_IDENTITY}")
else
  SIGN_ARGS=(--force --timestamp=none --sign -)
fi

# Strip pre-existing vendor signatures (e.g., .NET runtime dylibs) and sign every subcomponent
# inside Contents/MacOS/ before signing the main Folio executable and outer Folio.app bundle.
find "${MACOS_DIR}" -type f ! -name "Folio" -print0 | while IFS= read -r -d '' bin; do
  codesign --remove-signature "${bin}" 2>/dev/null || true
  codesign "${SIGN_ARGS[@]}" "${bin}"
done

codesign --remove-signature "${MACOS_DIR}/Folio" 2>/dev/null || true
codesign "${SIGN_ARGS[@]}" --entitlements "${SCRIPT_DIR}/entitlements.plist" "${MACOS_DIR}/Folio"
codesign "${SIGN_ARGS[@]}" --entitlements "${SCRIPT_DIR}/entitlements.plist" "${APP_BUNDLE}"

echo "==> Verifying code signature..."
codesign --verify --deep --strict --verbose=2 "${APP_BUNDLE}"

if [ "${MODE}" = "skip-dmg" ]; then
  echo "==> Verified macOS .app bundle at ${APP_BUNDLE} (skip-dmg mode)."
  exit 0
fi

echo "==> Building drag-to-Applications DMG (dist/Folio-${RID}.dmg)..."
mkdir -p "${DMG_STAGE}"
cp -R "${APP_BUNDLE}" "${DMG_STAGE}/Folio.app"
ln -s /Applications "${DMG_STAGE}/Applications"

DMG_OUT="${DIST_DIR}/Folio-${RID}.dmg"
rm -f "${DMG_OUT}"
hdiutil create \
  -volname "Folio ${VERSION}" \
  -srcfolder "${DMG_STAGE}" \
  -ov \
  -format UDZO \
  "${DMG_OUT}"

ls -lh "${DMG_OUT}"
echo "==> Done: ${DMG_OUT}"
