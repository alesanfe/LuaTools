#!/usr/bin/env bash
# Install the LuaTools Linux client for the current user.
# Ported from Kanax01/LuaTools-Linux (MIT) installer.sh — ADR-0018 slice 6.
#
#   ./installer.sh                     # install under ~/.local, menu entry included
#   ./installer.sh --prefix /opt/x     # install elsewhere
#   ./installer.sh --uninstall         # remove the program and menu entry (config is kept)
#
# Publishes a self-contained build, so the installed app does not need the .NET runtime; the SDK is
# only required here. If no SDK is found, one is installed into ~/.dotnet automatically.
set -euo pipefail

SRC_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$SRC_DIR/src/LuaTools.Presentation.Avalonia/LuaTools.Presentation.Avalonia.csproj"
ICON_SRC="$SRC_DIR/src/LuaTools.Presentation.Avalonia/Assets/logo.png"

PREFIX="${PREFIX:-$HOME/.local}"
DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
APP_DIR="$PREFIX/lib/luatools"
BIN_PATH="$PREFIX/bin/luatools"
DESKTOP_DIR="$DATA_HOME/applications"
DESKTOP_FILE="$DESKTOP_DIR/luatools.desktop"

die() { echo "error: $*" >&2; exit 1; }

if [ "${1:-}" = "--uninstall" ]; then
    rm -rf "$APP_DIR"
    rm -f "$BIN_PATH" "$DESKTOP_FILE"
    echo "LuaTools removed (user config kept)."
    exit 0
fi
if [ "${1:-}" = "--prefix" ]; then
    [ -n "${2:-}" ] || die "--prefix needs a value"
    PREFIX="$2"
    APP_DIR="$PREFIX/lib/luatools"
    BIN_PATH="$PREFIX/bin/luatools"
fi

command -v dotnet >/dev/null 2>&1 || {
    echo "No .NET SDK found; installing one into ~/.dotnet..."
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh         || die "could not download the SDK installer"
    bash /tmp/dotnet-install.sh --channel 8.0 --install-dir "$HOME/.dotnet"         || die "SDK install failed"
    export PATH="$HOME/.dotnet:$PATH"
}

echo "Publishing self-contained build..."
dotnet publish "$PROJECT" -c Release -r linux-x64 --self-contained true     -p:PublishSingleFile=true -o "$APP_DIR"     || die "publish failed"
chmod +x "$APP_DIR/LuaTools" 2>/dev/null || true

mkdir -p "$PREFIX/bin"
cat > "$BIN_PATH" <<EOF
#!/usr/bin/env bash
exec "$APP_DIR/LuaTools" "\$@"
EOF
chmod +x "$BIN_PATH"

# desktop entry
mkdir -p "$DESKTOP_DIR"
ICON_TARGET="$APP_DIR/logo.png"
if [ -f "$ICON_SRC" ]; then cp "$ICON_SRC" "$ICON_TARGET"; fi
cat > "$DESKTOP_FILE" <<EOF
[Desktop Entry]
Type=Application
Name=LuaTools
Comment=Manage Steam lua/manifest configurations
Exec=$BIN_PATH
Icon=$ICON_TARGET
Terminal=false
Categories=Utility;Game;
EOF

echo "Installed: $BIN_PATH"
echo "Menu entry: $DESKTOP_FILE"
