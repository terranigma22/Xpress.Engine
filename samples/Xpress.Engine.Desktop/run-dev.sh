#!/bin/zsh
# Abre Xpress Copy en modo desarrollo: compila el servidor .NET, arranca Vite y abre la ventana Tauri.
# Uso: ./run-dev.sh
set -euo pipefail
cd "$(dirname "$0")/app"
[[ -d node_modules ]] || npm ci --silent
exec npx tauri dev
