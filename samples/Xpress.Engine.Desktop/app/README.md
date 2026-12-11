# Xpress Copy — app de escritorio (prueba de concepto)

Tauri v2 + React. La interfaz habla con `xpress-engine-server` (`src/Xpress.Engine.Server`, sobre la librería `src/Xpress.Engine.Host`), un proceso .NET local
(127.0.0.1:5199) que aloja el engine. Tauri lo arranca al abrir la app y lo cierra al salir.

La pestaña de Telegram es cosa de la demo: `xpress-copy-telegram` (`samples/Xpress.Engine.Desktop.Telegram`,
127.0.0.1:5201) es otro proceso .NET que lee `/api/snapshot` y publica en el canal. **No forma parte del
motor ni de sus librerías**: se arranca y se cierra con la app, igual que el servidor.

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

Deja `Xpress Copy.app` y un `.dmg` en `src-tauri/target/<destino>/release/bundle/`. De momento los dos
procesos .NET van **framework-dependent**: el Mac de pruebas necesita .NET 11 + ASP.NET Core Runtime 11.
Para que el Mac del cliente no necesite .NET, `../build-mac.sh --self-contained` (el `.app` pasa de
~14 MB a ~230 MB).
Sin firmar ni notarizar: en otro Mac se abre la primera vez con clic derecho → Abrir.

## Instaladores en GitHub

En cada subida a `main`, el flujo `Build` (`.github/workflows/build.yml`) genera la app para Windows
(`.exe` y `.msi`), macOS Apple Silicon e Intel (`.dmg`) y Linux (`.deb`, `.rpm` y `.AppImage`). Se
descargan desde la ejecución, en «Artifacts».
