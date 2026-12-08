# Xpress Engine

Los motores de Xpress Suite, limpios y multiplataforma:

| Proyecto | Qué es |
|---|---|
| `src/Xpress.Engine.Copy` | Motor de copia (este README) |
| `Xpress.Engine.Convert` | Motor del Converter (pendiente) |
| `samples/Xpress.Engine.Desktop` | App de escritorio (Tauri + React) con su servidor; podrá servir a los dos motores |
| `samples/Xpress.Engine.Copy.Tui` | Consola de pruebas del motor de copia |

## Motor de copia

Motor de copia de un origen a muchos destinos a la vez, sin cuellos de botella. Viene del
Copier de Xpress Suite, pero está limpio, es modular y funciona en Windows, macOS y Linux.

Con él, cualquiera puede crear su propio copiador escribiendo solo la interfaz.

## Lo mínimo

```csharp
using Xpress.Engine.Copy;

await using var engine = CopyEngine.Create();
var job = engine.Copy(@"D:\Series\The Show", to: [@"E:\", @"G:\"]);
var result = await job.Completion;   // copiados, omitidos, fallidos, cancelados
```

Todo tiene un valor por defecto. Solo se escribe lo que se quiere cambiar:

```csharp
var engine = CopyEngine.Create(new EngineOptions { SharedRam = 768.MB() });
var disco  = engine.AddTarget(@"E:\");                                                      // compartido
var usb    = engine.AddTarget(@"G:\", new TargetConfig { Read = Read.Isolated() });         // aislado

// Se tiran rutas sin esperar: el engine crea el lector de cada disco de origen y lo quita al terminar.
var job = engine.Copy([@"D:\Series\The Show", @"F:\Pelis\Estreno.mkv"], [disco, usb]);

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
- **Para PCs modestos y equipos grandes:** `Bounded` por defecto (como el Copier), con techo
  automático (RAM del sistema − reserva), 512 MB por destino compartido, 200 MB por destino aislado
  y 1 GB de RAM siempre libre para el sistema (en Windows y Linux).
- **Tres niveles de memoria, definidos por el engine:** *Básico* (PC de ~4 GB: Acotada, 2 GB de
  techo, 512 MB duros por dispositivo), *Intermedio* (PC de ~8 GB: Adelantamiento, 4 GB de techo,
  512 + 512 MB por dispositivo) y *Avanzado* (sin preset, todos los topes a mano). El techo se
  recorta a la RAM del equipo y el nivel recomendado se avisa, pero no se cambia solo.
- **Omite** los ficheros que ya están en el destino con el mismo tamaño y fecha (±100 s).
- **Tirar sin detenerse:** `Copy` y `job.Add` vuelven al instante; recorrer carpetas se hace en
  segundo plano, en orden. Una ruta que no existe se avisa con `ItemFailed` y no para lo demás.
- **Lectores temporales, uno por volumen de origen:** el engine crea el lector de `D:\` cuando
  le llega algo de ahí y lo quita al quedarse sin trabajo. Todo lo que se tire desde D va a su
  cola: nunca dos lecturas a la vez del mismo volumen. Los lectores no son dispositivos. Los
  escritores aislados también son temporales.
- **Ficheros en vivo sin choques:** si un fichero ya va en camino hacia un destino, añadirlo otra
  vez se omite ("ya está en cola").
- **Reintentos con espera** (1 s y 3 s). Disco lleno o fichero demasiado grande para el destino
  fallan al momento, sin reintentar. Si el origen cambia durante la copia, se copia otra vez.
- **Desconexión = pausa forzada:** si un dispositivo se desconecta a mitad de copia, su sesión
  sigue viva, no gasta reintentos y continúa al volver. Lo reconoce por una marca de sesión oculta
  (`.xpress-session`) que escribe en el dispositivo mientras tiene trabajo, aunque vuelva con otra
  ruta; sin marca, por su identidad opcional (`DeviceIdentity`) y ficheros ya copiados. Ante la
  duda no reengancha y avisa. `target.Cancel()` cancela lo pendiente de un destino.
- **Estadísticas del dispositivo:** los ficheros y bytes de cada destino dicen lo que hay ahora
  en él: borrar un fichero descuenta, y volver a copiar la misma ruta cuenta una sola vez. El
  historial del día guarda aparte cada copia y cada borrado (para Hoy y cobros).
- **Velocidad media real:** el snapshot da la media de cada destino (bytes escritos entre el
  tiempo de trabajo, sin contar pausas) y la ETA sale de ella. Así no salta con la caché del
  sistema. La instantánea sigue disponible en `CurrentBytesPerSecond`.

El diseño completo, con las fases siguientes, está en `docs/diseno-engine.html`. La arquitectura
del motor (conceptos, flujo de una copia e invariantes) y por dónde empezar a leer el código están
en [`docs/arquitectura.md`](docs/arquitectura.md).

## Probarlo

```bash
dotnet test tests/Xpress.Engine.Copy.Tests
```

```bash
dotnet run --project samples/Xpress.Engine.Copy.Tui -- <origen> <destino1> iso:<destino2>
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

## App de escritorio en Windows

**Instalar (sin instalar nada más):** cada push a `main` ejecuta la acción `Windows` en GitHub, que
pasa los tests del engine en Windows y genera el instalador. En la ejecución, en **Artifacts**,
descarga `Xpress-Copy-Windows` y ejecuta el instalador `.exe` (o el `.msi`). Lleva dentro el servidor
del engine con su .NET, así que el PC no necesita .NET, Node ni Rust. Al no estar firmado, Windows
puede mostrar el aviso de SmartScreen («Más información → Ejecutar de todas formas»).

**Desarrollar en Windows:** hacen falta .NET 11, Node, Rust (rustup) y las Build Tools de Visual
Studio con «Desarrollo para el escritorio con C++». Después:

```
cd samples\Xpress.Engine.Desktop\app
npm install
npx tauri dev
```

## Documentación

La guía completa, en español e inglés, del motor (para desarrolladores) y de la app de escritorio
(para usarla) está en [`docs/site`](docs/site/index.html). En la app se abre con el botón
**Ayuda** de la barra lateral.

## Licencia

Apache License 2.0: ver [`LICENSE`](LICENSE) y [`NOTICE`](NOTICE). Se puede usar, modificar y
distribuir, también en productos cerrados y comerciales, conservando el aviso de copyright y la
licencia.
