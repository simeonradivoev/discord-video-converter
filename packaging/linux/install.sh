#!/bin/sh
# Installs Discord Video Converter for the current user (no root needed), or updates an existing install.
#   ./install.sh
# Adds: the app menu entry, "Open With" for videos, a "Discord quick convert" entry, Nautilus/Nemo scripts
# and a Dolphin right-click menu. Remove it all with ~/.local/opt/discord-video-converter/uninstall.sh
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
DATA=${XDG_DATA_HOME:-$HOME/.local/share}
APPDIR=$HOME/.local/opt/discord-video-converter
BIN=$HOME/.local/bin
EXE=$APPDIR/discord-video-converter
MIME="video/mp4;video/quicktime;video/x-matroska;video/webm;video/x-msvideo;video/x-m4v;video/x-ms-wmv;video/x-flv;video/mp2t;video/mpeg;video/3gpp;image/gif;"

mkdir -p "$APPDIR" "$BIN" "$DATA/applications" "$DATA/icons/hicolor/256x256/apps"
cp "$HERE/discord-video-converter" "$EXE.new"
chmod +x "$EXE.new"
mv -f "$EXE.new" "$EXE"
cp "$HERE/icon.png" "$DATA/icons/hicolor/256x256/apps/discord-video-converter.png"
cp "$HERE/README.md" "$HERE/uninstall.sh" "$APPDIR/"
chmod +x "$APPDIR/uninstall.sh"
ln -sf "$EXE" "$BIN/discord-video-converter"

# App menu + "Open With"
cat > "$DATA/applications/discord-video-converter.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Discord Video Converter
GenericName=Video Converter
Comment=Shrink videos to fit Discord's upload limit
Exec="$EXE" %F
Icon=discord-video-converter
Terminal=false
Categories=AudioVideo;Video;
MimeType=$MIME
StartupWMClass=DiscordVideoConverter
EOF

# "Open With" > Discord quick convert (converts right away with the saved settings)
cat > "$DATA/applications/discord-video-converter-quick.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Discord quick convert
Comment=Convert right away with your saved settings
Exec="$EXE" --quick %F
Icon=discord-video-converter
Terminal=false
NoDisplay=true
MimeType=$MIME
EOF

# Right-click > Scripts in Nautilus (GNOME Files) and Nemo (Cinnamon): selected files arrive as arguments
for fm in nautilus nemo; do
  mkdir -p "$DATA/$fm/scripts"
  printf '#!/bin/sh\nexec "%s" --quick "$@"\n' "$EXE" > "$DATA/$fm/scripts/Discord quick convert"
  printf '#!/bin/sh\nexec "%s" "$@"\n' "$EXE" > "$DATA/$fm/scripts/Open in Discord Video Converter"
  chmod +x "$DATA/$fm/scripts/Discord quick convert" "$DATA/$fm/scripts/Open in Discord Video Converter"
done

# Right-click menu in Dolphin (KDE): KF6 reads kio/servicemenus, KF5 kservices5/ServiceMenus
for dir in "$DATA/kio/servicemenus" "$DATA/kservices5/ServiceMenus"; do
  mkdir -p "$dir"
  cat > "$dir/discord-video-converter.desktop" <<EOF
[Desktop Entry]
Type=Service
ServiceTypes=KonqPopupMenu/Plugin
MimeType=$MIME
Actions=quick;open;
X-KDE-Submenu=Discord Video Converter

[Desktop Action quick]
Name=Quick convert for Discord
Icon=discord-video-converter
Exec="$EXE" --quick %F

[Desktop Action open]
Name=Open in app (trim, preview)
Icon=discord-video-converter
Exec="$EXE" %F
EOF
  chmod +x "$dir/discord-video-converter.desktop"  # KF6 only runs executable service menus
done

update-desktop-database "$DATA/applications" >/dev/null 2>&1 || true
gtk-update-icon-cache -q -t "$DATA/icons/hicolor" >/dev/null 2>&1 || true

echo "Installed to $APPDIR"
echo "Start it from your app menu, with 'discord-video-converter', or right-click a video > Open With."
case ":$PATH:" in *":$BIN:"*) ;; *) echo "(Note: $BIN is not on your PATH, so the command only works with its full path.)" ;; esac
if ! command -v ffmpeg >/dev/null 2>&1; then
  echo
  echo "ffmpeg is not installed yet. Install it with your package manager, e.g.:"
  echo "  sudo apt install ffmpeg      (Debian, Ubuntu, Mint)"
  echo "  sudo dnf install ffmpeg      (Fedora, with RPM Fusion)"
  echo "  sudo pacman -S ffmpeg        (Arch)"
fi
