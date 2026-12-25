# Xpress Engine Demo — app de escritorio (prueba de concepto)

Tauri v2 + React. La interfaz habla con `xpress-engine-server` (`src/Xpress.Engine.Server`), un proceso .NET local
(127.0.0.1:5199) con el motor nuevo, el explorador y su API. Tauri lo arranca al abrir la app y lo cierra al salir.

```bash
npm install
npx tauri dev
```

- Los dispositivos externos se activan solos como destino (en la carpeta configurada).
- Arrastra desde el Finder: sobre la selección, sobre una fila o a todos.

## App de macOS

```bash
../build-mac.sh          # Apple Silicon
../build-mac.sh --intel  # Mac con Intel (antes: rustup target add x86_64-apple-darwin)
```

Deja `Xpress Engine Demo.app` y un `.dmg` en `src-tauri/target/<destino>/release/bundle/`. De momento el
servidor .NET va **framework-dependent**: el Mac de pruebas necesita .NET 11 + ASP.NET Core Runtime 11.
Para que el Mac del cliente no necesite .NET, `../build-mac.sh --self-contained` (el `.app` pasa de
~14 MB a ~230 MB).
Sin firmar ni notarizar: en otro Mac se abre la primera vez con clic derecho → Abrir.

## Instalador de Windows, hecho en el Mac

```bash
../build-windows.sh
```

Deja el instalador `.exe` en `src-tauri/target/x86_64-pc-windows-msvc/release/bundle/nsis/`. Lleva .NET dentro: el
PC no necesita nada. Sin firmar: la primera vez Windows avisa (Más información → Ejecutar de todas formas).
