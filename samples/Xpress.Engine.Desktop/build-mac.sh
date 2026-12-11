#!/bin/zsh
# Xpress Copy para macOS: el .app y el .dmg. De momento los dos procesos .NET van
# framework-dependent: el Mac de pruebas necesita .NET 11 + ASP.NET Core Runtime 11.
#   ./build-mac.sh                  → Apple Silicon (M1, M2…)
#   ./build-mac.sh --intel          → Mac con Intel (necesita: rustup target add x86_64-apple-darwin)
#   ./build-mac.sh --self-contained → lleva el runtime dentro (el cliente no necesita .NET; ~200 MB más)
# Resultado: app/src-tauri/target/<destino>/release/bundle/{macos,dmg}/
set -euo pipefail
cd "$(dirname "$0")"

rid=osx-arm64; triple=aarch64-apple-darwin; self_contained=false
for arg in "$@"; do
  case "$arg" in
    --intel) rid=osx-x64; triple=x86_64-apple-darwin ;;
    --self-contained) self_contained=true ;;
    *) echo "Argumento desconocido: $arg" >&2; exit 1 ;;
  esac
done

echo "── Servidor del engine ($rid, self-contained: $self_contained)"
out="$(mktemp -d)"
dotnet publish ../../src/Xpress.Engine.Server -c Release -r "$rid" --self-contained "$self_contained" -p:PublishSingleFile=true -o "$out" -v q -nologo
mkdir -p app/src-tauri/binaries
cp "$out/xpress-engine-server" "app/src-tauri/binaries/xpress-engine-server-$triple"
rm -rf "${out:?}"

echo "── Publicador de Telegram de la demo ($rid, self-contained: $self_contained)"
tg="$(mktemp -d)"
dotnet publish ../Xpress.Engine.Desktop.Telegram -c Release -r "$rid" --self-contained "$self_contained" -p:PublishSingleFile=true -o "$tg" -v q -nologo
cp "$tg/xpress-copy-telegram" "app/src-tauri/binaries/xpress-copy-telegram-$triple"
rm -rf "${tg:?}"

echo "── App ($triple)"
cd app
[[ -d node_modules ]] || npm ci --silent   # sin tocar los de la app en desarrollo
# Los dos procesos solo se meten al construir (en tauri.macos.conf.json, «tauri dev» los exigiría en cada clon).
npx tauri build --target "$triple" --config '{"bundle":{"externalBin":["binaries/xpress-engine-server","binaries/xpress-copy-telegram"]}}'

echo "── Listo:"
ls -1d "src-tauri/target/$triple/release/bundle/macos/"*.app "src-tauri/target/$triple/release/bundle/dmg/"*.dmg
