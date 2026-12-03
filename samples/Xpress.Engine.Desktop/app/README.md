# Xpress Copy — app de escritorio (prueba de concepto)

Tauri v2 + React. La interfaz habla con `xpress-engine-server` (`../server`), un proceso .NET local
(127.0.0.1:5199) que aloja el engine. Tauri lo arranca al abrir la app y lo cierra al salir.

```bash
npm install
npx tauri dev
```

- Los dispositivos externos se activan solos como destino (en la carpeta configurada).
- Arrastra desde el Finder: sobre la selección, sobre una fila o a todos.
- Probada en macOS; Windows queda pendiente.
