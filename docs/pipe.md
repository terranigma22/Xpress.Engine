# Mandar una copia desde la shell (named pipe)

El engine puede escuchar tareas de copia por un named pipe, en Windows, macOS y Linux. Así, cualquier shell, script o explorador de ficheros le puede pedir una copia sin pasar por la interfaz.

Lo activa el cliente con `CopyPipe.Start(engine, nombre, resolve, ct)`; por defecto no hay pipe.

La app de escritorio lo abre siempre: el servidor arranca con `--pipe`.

## Dónde escucha

| Sistema | Pipe |
|---|---|
| Windows | `\\.\pipe\Xpress.Engine` |
| macOS y Linux | `~/.xpress/engine.pipe` (un socket de dominio Unix) |

Solo el usuario que corre la app puede conectarse.

## El mensaje

Se manda una línea JSON terminada en salto de línea y se recibe otra.

```text
→ {"sources":["/Users/ana/Series/Show"],"target":"/Volumes/USB ANA"}
← {"ok":true,"jobId":3}
```

- **`sources`**: los ficheros o carpetas, con su ruta completa. Tienen que existir.
- **`target`** (opcional): una carpeta o un dispositivo.
  - Con `target`, se copia al dispositivo que contiene esa carpeta, que se activa como destino si no lo estaba.
  - Sin `target`, se copia a todos los destinos activos, como al arrastrar a la ventana.
- **La respuesta de error** es `{"ok":false,"error":"..."}`:

| Error | Cuándo |
|---|---|
| `Invalid JSON.` | El mensaje no es un JSON válido. |
| `No sources.` | `sources` falta o está vacío. |
| `Source not found: …` | Alguno de los orígenes no existe. |
| `No device for target: …` | Ningún dispositivo contiene esa carpeta. |
| `No active targets.` | No hay `target` y ningún destino está activo. |

Cada destino usa la estructura de su categoría, como al tirar desde la app.

## Ejemplos

### macOS y Linux (bash o zsh)

```bash
echo '{"sources":["/Users/ana/Series/Show"],"target":"/Volumes/USB ANA"}' | nc -U ~/.xpress/engine.pipe
```

### Windows (PowerShell)

```powershell
$p = New-Object System.IO.Pipes.NamedPipeClientStream('.', 'Xpress.Engine', 'InOut')
$p.Connect(5000)
$w = New-Object System.IO.StreamWriter($p); $w.AutoFlush = $true
$w.WriteLine('{"sources":["D:\\Series\\Show"],"target":"E:\\"}')
(New-Object System.IO.StreamReader($p)).ReadLine()
$p.Dispose()
```

### Desde .NET

```csharp
var reply = await CopyPipe.SendAsync("Xpress.Engine", new PipeCopy(["D:\\Series\\Show"], "E:\\"));
```
