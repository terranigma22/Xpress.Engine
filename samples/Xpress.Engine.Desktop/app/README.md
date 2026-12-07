# Xpress Copy — app de escritorio (prueba de concepto)

Tauri v2 + React. La interfaz habla con `xpress-engine-server` (`src/Xpress.Engine.Server`, sobre la librería `src/Xpress.Engine.Host`), un proceso .NET local
(127.0.0.1:5199) que aloja el engine. Tauri lo arranca al abrir la app y lo cierra al salir.

```bash
npm install
npx tauri dev
```

- Los dispositivos externos se activan solos como destino (en la carpeta configurada).
- Arrastra desde el Finder: sobre la selección, sobre una fila o a todos.
- Probada en macOS; Windows queda pendiente.

## App de macOS

```bash
../build-mac.sh          # Apple Silicon
../build-mac.sh --intel  # Mac con Intel (antes: rustup target add x86_64-apple-darwin)
```

Deja `Xpress Copy.app` y un `.dmg` en `src-tauri/target/<destino>/release/bundle/`. El servidor del
engine va dentro del `.app` como un solo ejecutable con su .NET: el Mac del cliente no necesita .NET.
Sin firmar ni notarizar: en otro Mac se abre la primera vez con clic derecho → Abrir.

## Instaladores en GitHub

En cada subida a `main`, el flujo `Build` (`.github/workflows/build.yml`) genera la app para Windows
(`.exe` y `.msi`), macOS Apple Silicon e Intel (`.dmg`) y Linux (`.deb`, `.rpm` y `.AppImage`). Se
descargan desde la ejecución, en «Artifacts».
