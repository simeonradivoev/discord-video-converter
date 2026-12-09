#!/bin/sh
# Removes Discord Video Converter (everything install.sh added).
#   ./uninstall.sh           keeps your settings (~/.config/DiscordVideoConverter)
#   ./uninstall.sh --purge   deletes them too
set -eu
DATA=${XDG_DATA_HOME:-$HOME/.local/share}
APPDIR=$HOME/.local/opt/discord-video-converter

rm -f "$HOME/.local/bin/discord-video-converter"
rm -f "$DATA/applications/discord-video-converter.desktop" "$DATA/applications/discord-video-converter-quick.desktop"
rm -f "$DATA/icons/hicolor/256x256/apps/discord-video-converter.png"
for fm in nautilus nemo; do
  rm -f "$DATA/$fm/scripts/Discord quick convert" "$DATA/$fm/scripts/Open in Discord Video Converter"
done
rm -f "$DATA/kio/servicemenus/discord-video-converter.desktop" "$DATA/kservices5/ServiceMenus/discord-video-converter.desktop"
# only our own files, never the whole folder
rm -f "$APPDIR/discord-video-converter" "$APPDIR/README.md" "$APPDIR/uninstall.sh" "$APPDIR/error.log"
rmdir "$APPDIR" 2>/dev/null || true
if [ "${1:-}" = "--purge" ]; then rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/DiscordVideoConverter"; fi
update-desktop-database "$DATA/applications" >/dev/null 2>&1 || true
echo "Discord Video Converter was removed."
