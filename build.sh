#!/usr/bin/env bash
# Builds the app for Linux or macOS and packages it into build/ (the Windows build is build.bat).
#   ./build.sh               for this machine (linux-x64, linux-arm64, osx-arm64 or osx-x64)
#   ./build.sh <rid>         for another one, e.g. ./build.sh osx-x64
# Output: build/publish/DiscordVideoConverter (self-contained single file: no .NET needed to run it), plus
#   Linux: build/DiscordVideoConverter-<version>-<rid>.tar.gz   (with install.sh / uninstall.sh)
#   macOS: build/DiscordVideoConverter-<version>-<rid>.zip      ("Discord Video Converter.app", ad-hoc signed)
# Needs the .NET 8 SDK. The version comes from version.txt (maintained by release-please).
set -euo pipefail
cd "$(dirname "$0")"
VERSION=$(tr -d ' \r\n' < version.txt)
RID=${1:-}
if [ -z "$RID" ]; then
  case "$(uname -s)-$(uname -m)" in
    Linux-x86_64) RID=linux-x64 ;;
    Linux-aarch64) RID=linux-arm64 ;;
    Darwin-arm64) RID=osx-arm64 ;;
    Darwin-x86_64) RID=osx-x64 ;;
    *) echo "Unsupported platform: $(uname -s) $(uname -m)"; exit 1 ;;
  esac
fi
command -v dotnet >/dev/null || { echo ".NET SDK not found. Install the .NET 8 SDK from https://dot.net"; exit 1; }

rm -rf build/publish
mkdir -p build
dotnet publish src/App/App.csproj -nologo -v q -c Release -r "$RID" --self-contained -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o build/publish
APP=build/publish/DiscordVideoConverter
NAME=DiscordVideoConverter-$VERSION-$RID

case "$RID" in
  linux-*)
    STAGE=build/$NAME
    rm -rf "$STAGE"
    mkdir -p "$STAGE"
    cp "$APP" "$STAGE/discord-video-converter"
    cp icon.png README.md packaging/linux/install.sh packaging/linux/uninstall.sh "$STAGE/"
    chmod +x "$STAGE/discord-video-converter" "$STAGE/install.sh" "$STAGE/uninstall.sh"
    tar -C build -czf "build/$NAME.tar.gz" "$NAME"
    echo "Built version $VERSION: build/$NAME.tar.gz"
    ;;
  osx-*)
    BUNDLE="build/Discord Video Converter.app"
    rm -rf "$BUNDLE"
    mkdir -p "$BUNDLE/Contents/MacOS" "$BUNDLE/Contents/Resources"
    cp "$APP" "$BUNDLE/Contents/MacOS/DiscordVideoConverter"
    sed "s/@VERSION@/$VERSION/g" packaging/macos/Info.plist > "$BUNDLE/Contents/Info.plist"
    if command -v iconutil >/dev/null && command -v sips >/dev/null; then
      ICONSET=build/icon.iconset
      rm -rf "$ICONSET"
      mkdir -p "$ICONSET"
      for s in 16 32 128 256 512; do
        sips -z $s $s icon.png --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
        sips -z $((s * 2)) $((s * 2)) icon.png --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
      done
      iconutil -c icns "$ICONSET" -o "$BUNDLE/Contents/Resources/icon.icns"
      rm -rf "$ICONSET"
    fi
    # Ad-hoc signature: not notarized (first launch: right-click > Open), but required to run on Apple Silicon.
    if command -v codesign >/dev/null; then codesign --force --deep --sign - "$BUNDLE"; fi
    rm -f "build/$NAME.zip"
    if command -v ditto >/dev/null; then ditto -c -k --keepParent "$BUNDLE" "build/$NAME.zip"
    else (cd build && zip -qry "$NAME.zip" "Discord Video Converter.app"); fi
    echo "Built version $VERSION: build/$NAME.zip"
    ;;
  *)
    echo "Built version $VERSION: $APP"
    ;;
esac
