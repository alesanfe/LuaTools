#!/usr/bin/env bash
# verify-linux-wsl.sh - end-to-end Linux verification of the ADR-0018 port using WSL.
# Proves: linux build, --smoke fixture harness, GUI liveness under WSLg.
# Does NOT prove: real Steam pickup / shim loading (see ADR-0018 parity matrix).
set -euo pipefail
export PATH="$HOME/.dotnet:$PATH"
if ! command -v dotnet >/dev/null 2>&1; then
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/di.sh
    bash /tmp/di.sh --channel 8.0 --install-dir "$HOME/.dotnet" >/dev/null
fi
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [[ "$ROOT" == /mnt/* ]]; then
    mkdir -p "$HOME/luatools-verify"
    tar --exclude="*/bin" --exclude="*/obj" --exclude=.git -cf - -C "$ROOT" . | tar -xf - -C "$HOME/luatools-verify"
    ROOT="$HOME/luatools-verify"
fi
cd "$ROOT"
echo "=== build on linux ==="
dotnet build src/LuaTools.Presentation.Avalonia/LuaTools.Presentation.Avalonia.csproj -c Release --nologo -v q
echo "=== smoke harness ==="
dotnet run --project src/LuaTools.Presentation.Avalonia -c Release --no-build -- --smoke
echo "=== gui liveness ==="
if [ -n "${WAYLAND_DISPLAY:-}${DISPLAY:-}" ]; then
    dotnet run --project src/LuaTools.Presentation.Avalonia -c Release --no-build >/tmp/lt-gui.log 2>&1 &
    GUI_PID=$!
    sleep 12
    if kill -0 "$GUI_PID" 2>/dev/null; then
        echo "  PASS gui alive - visible on the Windows desktop via WSLg"
        kill "$GUI_PID" 2>/dev/null || true
    else
        echo "  FAIL gui died:"; cat /tmp/lt-gui.log; exit 1
    fi
else
    echo "  SKIP no display"
fi
echo "VERIFY LINUX OK"
