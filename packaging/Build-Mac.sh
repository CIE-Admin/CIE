#!/bin/bash
set -euo pipefail

# Build natively so the app host, bundled .NET runtime and signature all match the target Mac.
case "$(uname -m)" in
  arm64) arch=arm64 ;;
  x86_64) arch=x64 ;;
  *) echo "Unsupported Mac architecture" >&2; exit 1 ;;
esac
root="$(cd "$(dirname "$0")/.." && pwd)"
version="${CIE_RELEASE_VERSION:-$(dotnet msbuild "$root/Mac/CIE.Mac.csproj" -getProperty:Version)}"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
app="$stage/CIE Launcher.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$root/dist"
dotnet publish "$root/Mac/CIE.Mac.csproj" -c Release -r "osx-$arch" --self-contained true \
  -p:Version="$version" -p:DebugType=None -p:DebugSymbols=false -o "$app/Contents/MacOS"
iconset="$stage/CIE.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$root/Assets/CIE.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  sips -z "$((size*2))" "$((size*2))" "$root/Assets/CIE.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/CIE.icns"
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>CIE.Mac</string>
<key>CFBundleIdentifier</key><string>org.cie-community.launcher</string>
<key>CFBundleName</key><string>CIE Launcher</string>
<key>CFBundleIconFile</key><string>CIE.icns</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>CFBundleVersion</key><string>$version</string>
<key>LSMinimumSystemVersion</key><string>14.0</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
plutil -lint "$app/Contents/Info.plist"
chmod +x "$app/Contents/MacOS/CIE.Mac"
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"
if [[ "${CIE_TEST_MAC:-0}" == 1 ]]; then
  "$app/Contents/MacOS/CIE.Mac" --check-ui
fi
archive="CIE-macOS-$arch.zip"
ditto -c -k --sequesterRsrc --keepParent "$app" "$root/dist/$archive"
(cd "$root/dist" && shasum -a 256 "$archive" > "$archive.sha256")
