# Xpress Engine

Los motores de Xpress Suite, limpios y multiplataforma (Windows, macOS y Linux), en .NET.

El primero es el **motor de copia**: copia de un origen a muchos destinos a la vez sin cuellos de
botella, para que cualquiera pueda crear su propio copiador escribiendo solo la interfaz. Después
vendrá el motor del Converter.

## Qué hay en el repositorio

| Proyecto | Qué es |
|---|---|
| [`src/Xpress.Engine.Copy`](src/Xpress.Engine.Copy) | **El motor de copia.** Solo BCL, sin dependencias. Recibe rutas y copia; no sabe qué es un dispositivo |
| [`src/Xpress.Engine.Devices`](src/Xpress.Engine.Devices) | Dispositivos para cualquier app .NET: detección (tipo, bus, identidad) por sistema, vigilancia y auto-enganche como destino |
| [`src/Xpress.Engine.Platform`](src/Xpress.Engine.Platform) | Lo de cada sistema que el motor no lleva, como la papelera (`RecycleBin.Default`) para mover |
| [`src/Xpress.Engine.Host`](src/Xpress.Engine.Host) | Librería ASP.NET para interfaces que no son .NET: API HTTP, pipe, ajustes, «Hoy», sesiones guardadas, red entre equipos y página en vivo |
| [`src/Xpress.Engine.Server`](src/Xpress.Engine.Server) | El ejecutable `xpress-engine-server`, un proceso fino sobre el Host |
| [`samples/Xpress.Engine.Desktop`](samples/Xpress.Engine.Desktop) | **Xpress Copy**, la app de escritorio (Tauri + React) que arranca el servidor |
| [`tests/`](tests) | Tests de integración con carpetas temporales reales, comprobando byte a byte |
| [`docs/`](docs) | Diseño, arquitectura, rendimiento y la guía de uso |

## Usar el motor

```csharp
using Xpress.Engine.Copy;

await using var engine = CopyEngine.Create();
var job = engine.Copy(@"D:\Series\The Show", to: [@"E:\", @"G:\"]);
var result = await job.Completion;   // copiados, omitidos, fallidos, cancelados
```

Todo tiene un valor por defecto pensado para PCs modestos. Solo se escribe lo que se quiere cambiar:

```csharp
var engine = CopyEngine.Create(new EngineOptions { SharedRam = 768.MB() });
var disco  = engine.AddTarget(@"E:\");                                               // compartido
var usb    = engine.AddTarget(@"G:\", new TargetConfig { Read = Read.Isolated() });  // aislado
usb.Alias  = "Ana";                                                                  // se enseña «ANA»

// Copy y job.Add vuelven al instante: recorrer carpetas y copiar se hace en segundo plano.
var job = engine.Copy([@"D:\Series\The Show", @"F:\Pelis\Estreno.mkv"], [disco, usb]);

usb.Pause(); usb.Resume(); disco.Priority = 10; job.CancelFile(transferId);
job.Add(@"D:\Pelis\Otra.mkv");                                                       // en vivo

await foreach (var e in engine.Events) { /* FileCompleted, FileFailed, JobFinished... */ }
var foto = engine.GetSnapshot();                                                     // para pintar la UI
```

## Cómo copia

- **Un lector por disco de origen.** Lee cada fichero una vez y reparte cada trozo, sin copiar
  bytes, a todos los destinos compartidos. Se crea al llegar trabajo de ese disco y desaparece al
  acabarlo: nunca hay dos lecturas a la vez del mismo volumen.
- **Destinos aislados.** Memorias USB y teléfonos leen el origen por su cuenta, con su propio
  lector y escritor, para que uno lento no frene a los demás.
- **Ficheros pequeños como la suite.** Los de 1 MB o menos no pasan por el lector: cada disco
  compartido los copia él mismo, enteros y en orden (`SmallFileCopy.Direct`, por defecto). Así va
  rápido también en discos mecánicos. Con `Shared` van por el lector como los grandes.
- **Seguro.** Todo se escribe en `.xpart` y se renombra solo cuando está completo y verificado: un
  fichero con su nombre final siempre está entero. Un error reintenta el fichero entero; disco
  lleno o fichero demasiado grande fallan al momento.
- **Omite** lo que ya está en el destino con el mismo tamaño y fecha (±100 s).
- **«No caben».** Lo que no cabe en un destino va, en orden, a su lista «No caben», que se vuelve a
  encolar sola cuando hay sitio.
- **Desconectar es una pausa.** Si un dispositivo se desconecta a mitad de copia, su sesión sigue
  viva, no gasta reintentos y continúa al volver. Lo reconoce por una marca de sesión oculta o por
  su identidad; ante la duda no se reengancha y avisa.
- **Control en vivo:** pausa por destino, prioridad, cancelar un fichero o un destino, y añadir
  trabajo a una copia en marcha.
- **Memoria acotada** por destino y en total, con una reserva de RAM libre para el sistema, y tres
  niveles (*Básico*, *Intermedio* y *Avanzado*).
- **Contadores reales.** Los ficheros, bytes y % de cada destino dicen lo que hay en el
  dispositivo; la velocidad media y la ETA no cuentan las pausas.
- **Alias opcional** por destino (`Target.Alias`), siempre en mayúsculas, para que la interfaz lo
  enseñe en lugar del nombre del disco.

Las reglas que nunca se rompen (un solo lector por volumen, nada de `.xpart` al terminar, la RAM
vuelve a 0…) las comprueban los tests de estrés en cada cambio.

## La app de escritorio: Xpress Copy

Una interfaz completa sobre el motor: destinos con su progreso, explorador, lista de trabajo,
historial del día y ajustes por tipo de dispositivo. Además:

- **Red:** copia a los discos de otros equipos con la app, emparejados una vez con un código.
- **Página en vivo para clientes:** una web de solo lectura con cómo va la copia de cada
  dispositivo, con buscador y filtros. Se abre desde el móvil en la misma wifi, también con un QR.

Para instalarla: cada subida a `main` ejecuta la acción **Build** en GitHub, que pasa los tests y
genera los instaladores de Windows, macOS y Linux. Se descargan desde la ejecución, en
**Artifacts**. Llevan dentro el servidor del motor con su .NET, así que no hace falta instalar nada
más. Al no estar firmados, el sistema puede avisar la primera vez.

## Desarrollar

Hacen falta .NET 11, Node y Rust (en Windows, también las Build Tools de Visual Studio con
«Desarrollo para el escritorio con C++»).

```bash
dotnet build Xpress.Engine.slnx
```

```bash
dotnet test tests/Xpress.Engine.Copy.Tests
```

```bash
dotnet test tests/Xpress.Engine.Devices.Tests && dotnet test tests/Xpress.Engine.Host.Tests && dotnet test tests/Xpress.Engine.Platform.Tests
```

La app, con su servidor, en modo desarrollo:

```bash
cd samples/Xpress.Engine.Desktop/app && npm install && npx tauri dev
```

Antes de cambiar el comportamiento del motor, lee [`CLAUDE.md`](CLAUDE.md) (principios e
invariantes) y el diseño.

## Documentación

- [`docs/arquitectura.md`](docs/arquitectura.md): conceptos, flujo de una copia y por dónde empezar a leer el código.
- [`docs/diseno-engine.html`](docs/diseno-engine.html): el diseño completo, valores por defecto y fases.
- [`docs/rendimiento.md`](docs/rendimiento.md): lo medido y por qué el motor es como es.
- [`docs/site`](docs/site/index.html): la guía, en español e inglés, del motor y de la app. En la app se abre con **Ayuda**.

## Licencia

Apache License 2.0: ver [`LICENSE`](LICENSE) y [`NOTICE`](NOTICE). Se puede usar, modificar y
distribuir, también en productos cerrados y comerciales, conservando el aviso de copyright y la
licencia.
