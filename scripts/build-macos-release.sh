#!/usr/bin/env bash
# Builds NothingEarPC.app and packs it as a .dmg and a portable .zip. Runs on macOS.
# Usage: build-macos-release.sh <osx-arm64|osx-x64>
set -euo pipefail

RID="${1:?Usage: build-macos-release.sh <osx-arm64|osx-x64>}"
ARCH="${RID#osx-}"
cd "$(dirname "$0")/.."
VERSION="$(sed -n 's:.*<AppVersion>\(.*\)</AppVersion>.*:\1:p' Directory.Build.props | head -n 1)"
DIST="$PWD/dist/macos"
STAGE="${DIST}/staging-${ARCH}"
APP="${STAGE}/NothingEarPC.app"
rm -rf "${STAGE}"
mkdir -p "${APP}/Contents/MacOS" "${APP}/Contents/Resources"

dotnet publish src/mac/EarPC.Mac.App/EarPC.Mac.App.csproj -c Release -r "${RID}" --self-contained true --nologo \
  -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o "${STAGE}/publish"
cp "${STAGE}/publish/NothingEarPC" "${APP}/Contents/MacOS/NothingEarPC"
chmod 0755 "${APP}/Contents/MacOS/NothingEarPC"
# Everything in the app must run on the oldest macOS that Info.plist promises.
OLDEST="$(sed -n 's:.*LSMinimumSystemVersion</key><string>\(.*\)</string>.*:\1:p' packaging/macos/Info.plist)"
for file in "${STAGE}"/publish/NothingEarPC "${STAGE}"/publish/*.dylib; do
  [[ -f "${file}" ]] || continue
  needs="$(otool -l "${file}" | awk '/LC_BUILD_VERSION|LC_VERSION_MIN_MACOSX/ {found=1} found && !needs && ($1 == "minos" || $1 == "version") {needs = $2} END {print needs}')"
  echo "$(basename "${file}") needs macOS ${needs}"
  [[ -n "${needs}" && "$(printf '%s\n' "${needs}" "${OLDEST}" | sort -V | tail -n 1)" == "${OLDEST}" ]] ||
    { echo "$(basename "${file}") does not run on macOS ${OLDEST}" >&2; exit 1; }
done
sed "s/\${VERSION}/${VERSION}/g" packaging/macos/Info.plist > "${APP}/Contents/Info.plist"
plutil -lint "${APP}/Contents/Info.plist"
cp LICENSE "${APP}/Contents/Resources/LICENSE"

ICONS="${STAGE}/AppIcon.iconset"
mkdir -p "${ICONS}"
for size in 16 32 128 256 512; do
  sips -z "${size}" "${size}" icons/dark_mode.png --out "${ICONS}/icon_${size}x${size}.png" >/dev/null
  sips -z $((size * 2)) $((size * 2)) icons/dark_mode.png --out "${ICONS}/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "${ICONS}" -o "${APP}/Contents/Resources/AppIcon.icns"

# Signed without an Apple certificate: Apple silicon runs no unsigned code at all.
codesign --force --sign - --identifier io.github.trelowney.nothing-ear-pc "${APP}"
codesign --verify --strict --verbose=2 "${APP}"

IMAGE="${STAGE}/image"
mkdir -p "${IMAGE}"
cp -R "${APP}" "${IMAGE}/"
ln -s /Applications "${IMAGE}/Applications"
DMG="${DIST}/NothingEarPC-macos-${ARCH}.dmg"
rm -f "${DMG}"
# hdiutil sometimes finds the new volume busy.
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "Nothing Ear (PC)" -srcfolder "${IMAGE}" -fs HFS+ -format UDZO -ov "${DMG}" >/dev/null 2>&1; then break; fi
  [[ "${attempt}" -lt 5 ]] || { echo "hdiutil could not create ${DMG}" >&2; exit 1; }
  sleep 4
done
hdiutil verify "${DMG}" >/dev/null 2>&1

PORTABLE="${STAGE}/NothingEarPC-Portable"
mkdir -p "${PORTABLE}"
cp -R "${APP}" "${PORTABLE}/"
echo "Portable mode enabled. Settings are stored in the data folder beside the app." > "${PORTABLE}/portable.mode"
cat > "${PORTABLE}/README.txt" <<TXT
Nothing Ear (PC) v${VERSION} for macOS, portable

The app is not signed with an Apple certificate, so macOS blocks a downloaded copy. Open Terminal, type
    xattr -dr com.apple.quarantine 
with a space at the end, drag this folder into the window and press Enter. Then open NothingEarPC.app.

Keep the app, portable.mode and the data folder together. Without portable.mode next to it, the app stores
its settings in ~/Library/Application Support/NothingEarPC.
TXT
ZIP="${DIST}/NothingEarPC-Portable-macos-${ARCH}.zip"
rm -f "${ZIP}"
ditto -c -k --norsrc --keepParent "${PORTABLE}" "${ZIP}"
ls -l "${DIST}"
