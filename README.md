# Xpress Copy Engine

Motor de copia de un origen a muchos destinos a la vez, sin cuellos de botella. Viene del
Copier de Xpress Suite, pero está limpio, es modular y funciona en Windows, macOS y Linux.

Con él, cualquiera puede crear su propio copiador escribiendo solo la interfaz.

## Lo mínimo

```csharp
using Xpress.Copy;

await using var engine = CopyEngine.Create();
var job = engine.Copy(@"D:\Series\The Show", to: [@"E:\", @"G:\"]);
var result = await job.Completion;   // copiados, omitidos, fallidos, cancelados
```

Todo tiene un valor por defecto. Solo se escribe lo que se quiere cambiar:

```csharp
var engine = CopyEngine.Create(new EngineOptions { SharedRam = 768.MB() });
var disco  = engine.AddTarget(@"E:\");                                                      // compartido
var usb    = engine.AddTarget(@"G:\", new TargetConfig { Read = Read.Isolated() });         // aislado

var job = engine.Copy(Source.Paths(@"D:\Series\The Show"), [disco, usb]);

usb.Pause(); usb.Resume(); disco.Priority = 10; job.CancelFile(transferId);
job.Add(@"D:\Pelis\Estreno.mkv");                                                          // en vivo

await foreach (var e in engine.Events) { /* FileCompleted, FileFailed, JobFinished... */ }
var foto = engine.GetSnapshot();                                                            // para pintar la UI
```

## Qué hace (fase E1)

- **Lectura compartida:** un solo lector por origen lee cada fichero una vez y reparte cada
  trozo, por referencia y sin copiar bytes, a todos los destinos compartidos.
- **Lectura aislada:** un destino lee el origen por su cuenta, pensado para memorias USB y
  teléfonos, para no frenar a los demás.
- **Escritura segura:** todo se escribe en `.xpart` y se renombra solo cuando está completo y
  verificado. Ante un error se reintenta el fichero entero (2 reintentos por defecto).
- **Control en vivo:**
  - pausa por destino (el aislado se queda en el mismo byte);
  - cancelar un solo fichero;
  - prioridad;
  - añadir ficheros a un trabajo en marcha.
- **Para PCs modestos:** 512 MB para el reparto compartido, 200 MB por destino aislado y 1 GB
  de RAM siempre libre para el sistema (en Windows y Linux).
- **Omite** los ficheros que ya están en el destino con el mismo tamaño y fecha (±100 s).
- **Velocidad media real:** el snapshot da la media de cada destino (bytes escritos entre el
  tiempo de trabajo, sin contar pausas) y la ETA sale de ella. Así no salta con la caché del
  sistema. La instantánea sigue disponible en `CurrentBytesPerSecond`.

El diseño completo, con las fases siguientes, está en `docs/diseno-engine.html`.

## Probarlo

```bash
dotnet test tests/Xpress.Copy.Tests
```

```bash
dotnet run --project samples/Xpress.Copy.Tui -- <origen> <destino1> iso:<destino2>
```

`iso:` delante de un destino hace que lea aislado. `--bench` copia sin interfaz y muestra los
tiempos. `--ram MB` y `--chunk MB` cambian la RAM compartida y el trozo del lector.

Teclas de la TUI:

| Tecla | Acción |
|---|---|
| ↑ / ↓ | Elegir destino |
| espacio | Pausar o continuar |
| `c` | Cancelar el fichero en curso |
| `+` / `-` | Prioridad |
| `q` | Salir |
