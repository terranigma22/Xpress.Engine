# Plan: Xpress Copy Engine, un motor de copia limpio, eficiente y modular

## Contexto
El motor de Xpress Suite Copier, en `Xpress.Suite.Copier/Application/Models/Process/`, es muy
potente, pero vive atado a la UI, a la base de datos, a los pagos y a Windows.

Objetivo: un **engine independiente** con el que cualquier persona pueda crear su propio copiador
escribiendo solo su interfaz, y que conserve lo que hace único a Xpress.

Fuera de alcance por ahora: UI, pagos, sesiones y estadísticas, catálogo, continuar serie,
Everything, licencia, shell, matrices. Todo eso se montará encima más adelante como consumidores
del engine. El engine no los conoce.

Esta semana es solo diseño: los entregables son documentos, sin código.

## Qué potencia de Xpress debe tener el engine (y casi ningún copiador tiene)
1. **Dos modos de lectura por destino**, como hoy:
   - **Compartido (fan-out):** para destinos de disco (internos, externos, red). Un solo
     lector por origen lee cada trozo una vez y lo reparte a todos esos destinos.
   - **Aislado:** para destinos lentos o extraíbles (memorias USB, teléfonos). Cada uno lee el
     origen por su cuenta con trozos pequeños, así no frena al lector compartido. Además, las
     lecturas repetidas del mismo fichero suelen salir de la caché del sistema operativo.
   - El engine no sabe qué es una USB. El modo lo pone el cliente en la configuración del
     destino (`TargetConfig`).
2. **Destinos vivos.** Se añaden o quitan dispositivos y ficheros mientras la copia está en
   marcha.
3. **Prioridades dinámicas** entre destinos: manual, por porcentaje, por velocidad o por bytes
   restantes.
4. **Cambiar o ayudar lector:** repartir la lectura con otro origen físico que tenga el mismo
   contenido, nunca con dos lectores sobre el mismo disco. Hay que confirmar con el usuario que
   "Ayudar a lector" funciona así hoy.
5. **Control fino:** pausar o continuar por destino y global, cancelar un solo fichero, y
   reintentar o recopiar los ficheros con errores.
6. **Presupuesto de RAM.** Se adapta a la memoria libre sin bloquearse.
7. **Escritura configurable por destino:** con buffer, sin caché o write-through, y otros tipos
   de destino mediante drivers. El engine no decide cuál; ver "Configuración del destino".
8. **Omitir lo que ya está copiado** y **reanudar** tras desconexión o reinicio.

## Principios
- Sin dependencias externas en el core: solo `net11.0` y BCL (Channels, RandomAccess,
  NativeMemory).
- Ni UI, ni base de datos, ni estáticos globales, ni service locator. Todo se inyecta.
- Lo que depende del sistema operativo va detrás de una interfaz y en un paquete aparte.
- El engine solo emite eventos y snapshots. Quien lo usa decide qué mostrar o guardar.
- Corregir de raíz los defectos encontrados, sin portarlos.

## API pública mínima (cómo se usaría)
```csharp
var engine = CopyEngine.Create();   // todo por defecto

// Los TargetConfig los arma el cliente (ver "Configuración del destino")
var disco = engine.AddTarget(perfilDisco with { Root = @"E:\" });
var red   = engine.AddTarget(perfilDisco with { Root = @"\\pc2\pelis", WriteMode = WriteMode.Buffered });
var usb   = engine.AddTarget(perfilMemoria with { Root = @"G:\" });

var job = engine.Copy(Source.Paths(@"D:\Series\Show"), to: [disco, red, usb],
                      new CopyOptions { Structure = Structure.KeepFolder, SkipIdentical = true });

await foreach (var e in engine.Events)   // Progress, FileCompleted, FileFailed, TargetFinished...
    Console.WriteLine(e);

red.Pause(); red.Resume(); job.CancelFile(fileId); disco.Priority = 10;
```
Conceptos:
- `Source`: de dónde se lee.
- `Target`: un destino; es un driver.
- `CopyJob`: ficheros → destinos.
- `Transfer`: un fichero hacia un destino.
- `CopyEvent` / `EngineSnapshot`.

## Arquitectura interna
```
CopyEngine (fachada)
 ├─ Planner        expande Source→ficheros, aplica Structure, SkipIdentical, comprueba espacio
 ├─ Scheduler      decide qué fichero leer ahora (IPriorityStrategy) y respeta el presupuesto de RAM
 ├─ ReadPipeline   un lector por origen físico, trozos de tamaño configurable, lectores auxiliares
 ├─ FanOut         modo compartido: reparte cada trozo a N destinos de disco (buffers del pool
 │                 por referencia); modo aislado: lector propio por destino (memorias, teléfonos)
 ├─ WritePipeline  uno por Target; escribe .part y renombra al completar
 ├─ Targets        ITargetDriver: LocalFileDriver (core), UnbufferedDriver (Windows), MTP (plugin)
 ├─ Control        PauseGate asíncrono, cancelación por engine/destino/fichero, reintentos, watchdog
 ├─ Journal        IJobJournal (por defecto JSON Lines local) para reanudar
 └─ Telemetry      velocidad (media móvil exponencial), ETA, snapshots limitados (~4 por segundo)
```

### Cómo funciona el reparto (fan-out) sin cuellos de botella
**Buffers del pool compartidos por referencia** (lo que hoy hace `SectionOwner`, pero en el orden
correcto):
1. Al arrancar se reserva un pool de bloques de memoria, por ejemplo de 7 MB, que se reutilizan
   siempre. No hay basura para el GC.
2. El lector llena un bloque y lo entrega a la vez a todos los destinos, sin copiar los bytes.
   El bloque lleva un contador igual al número de destinos que aún deben escribirlo.
3. Cada escritor, al terminar de escribir ese bloque, resta 1 al contador. Cuando llega a 0, el
   bloque vuelve al pool y el lector lo usa para el siguiente trozo.
4. Corrección de raíz: el contador se fija antes de entregar el bloque. Así nunca vuelve al pool
   mientras otro destino lo está usando.

**Desacople del destino lento** (solo entre destinos de disco en modo compartido; por ejemplo,
SSD interno a 400 MB/s, disco externo a 120 MB/s y carpeta de red a 20 MB/s):
- Hoy, para cada trozo, el lector espera a cada canal por turnos.
  - Los canales tienen capacidad para el fichero entero, así que el destino lento acumula RAM.
  - Cuando se llega al límite de RAM, todos se frenan al ritmo del más lento.
- **Lecturas en paralelo por origen (`Source.MaxParallelReads`)**, cambiable en caliente por el
  cliente. Valores típicos: 1 en HDD, 2 a 4 en NVMe, a probar en red.
  - Cada lectura es un fichero y el Scheduler rellena los huecos priorizando los destinos que
    esperan.
  - Todas las lecturas comparten el pool y `SharedRam`.
  - Subir N arranca lecturas al momento. Bajar N deja terminar el fichero en curso, sin cortar.
  - El engine no ajusta N por su cuenta; publica estadísticas por lectura para que el cliente
    decida.
- **Regla de oro: todas las lecturas de un origen pasan por su único lector, con un máximo de
  `MaxParallelReads` a la vez.** Ningún escritor lee por su cuenta.
  Dos lecturas simultáneas sobre un HDD o una red se estorban (saltos de cabezal, ancho de
  banda compartido) y bajan la velocidad de todos. Por eso se descartó la idea de que el destino
  lento relea él mismo.
- El lector elige qué trozo leer a continuación. Los trozos que debe un destino retrasado quedan
  como "deuda" en la cola del propio lector, nunca en otro hilo:
  1. Mientras haya RAM, todo es como hoy: se lee una vez y el lento acumula en memoria.
  2. Si se agota la RAM, el lector no se congela. Libera lo que el lento aún no escribió y sigue
     sirviendo a los rápidos. Lo que el lento debe se apunta como deuda (fichero y byte de
     inicio).
  3. El mismo lector paga esa deuda leyendo bloques grandes y secuenciales cuando conviene: cuando
     los rápidos tienen su cola llena o terminan. Nunca lo hace en paralelo con otra lectura.
- A validar con benchmark en E2, con origen HDD, SSD y red, frente al comportamiento actual.
  `SlowTargetPolicy.Wait` (el actual) es el valor por defecto mientras no se demuestre que la
  deuda gana.

### Qué no sabe el engine
El engine no conoce WMI, letras de unidad, USB, teléfonos ni tipos de dispositivo. Recibe
destinos (una ruta o un `ITargetDriver`) y orígenes (rutas o un `ISourceReader`) y los copia de
la mejor forma posible. La detección de dispositivos, MTP, expulsar y formatear son features del
copiador que se construyen encima.

### Configuración del destino (la decide el cliente al configurar el dispositivo)
El engine no supone nada. Cada destino se registra con un `TargetConfig` que rellena el cliente:
```csharp
var usb = engine.AddTarget(new TargetConfig
{
    Root      = @"G:\",
    Read      = Read.Isolated(chunk: 2.MB()),   // o Read.Shared(maxLag: 64.MB()), sin tamaño de trozo
    WriteMode = WriteMode.Buffered,     // Buffered | Unbuffered (como el Copier)
    Verify    = VerifyMode.None,        // None | Size | Hash
    Driver    = null                    // null = sistema de ficheros; o un ITargetDriver (MTP...)
});
```
- El engine ejecuta exactamente lo configurado. No mide ni deduce, y no cambia el modo por
  tipo de dispositivo.
- Si la configuración es imposible (por ejemplo `Unbuffered` en un driver que no lo soporta),
  el engine la rechaza con un error claro al hacer `AddTarget`. No la sustituye en silencio.
- Los perfiles del tipo "memoria USB = Isolated + Buffered + 2 MB" o "disco = Shared +
  Unbuffered + 7 MB" son del cliente. Xpress Copier los tendrá en su propia configuración.
- **Tamaño de trozo:** en modo compartido lo fija el lector del origen (`Source.Chunk`), uno solo
  para todos los destinos compartidos, porque el bloque es el mismo para todos. Solo un destino
  aislado tiene su propio tamaño (`Read.Isolated(chunk)`). Si un destino compartido escribe sin
  caché y el trozo del lector no es múltiplo de su tamaño de sector, el engine rechaza el
  destino al añadirlo.

### Corte a mitad de un fichero (la seguridad manda)
Una pausa no es un corte: el fichero sigue abierto y continúa en el mismo byte. Ante un corte
real (desconexión, apagón, error, cierre), la regla es: **ante cualquier duda, se copia el
fichero entero**.
- `Resume.Restart` (por defecto): se borra el `.xpart` y se copia completo, como hoy.
- `Resume.Checkpoint(every: 1.GB())` (opcional, por destino):
  1. Cada tramo, el engine hace un flush y solo después anota en el journal el byte seguro N.
  2. Al reanudar, comprueba que el origen no cambió (tamaño y fecha) y que el `.xpart` llega
     al menos hasta N.
  3. Compara 16 MB antes de N entre origen y destino.
  4. Continúa desde N.
  5. Verifica con hash el tramo de unión al terminar.

  Cualquier fallo en estos pasos supone Restart.
- Si el driver no admite escribir desde una posición (algunos MTP) o no se puede confirmar el
  flush, ese destino usa Restart y se emite un evento.

### Valores por defecto
Todo tiene un valor por defecto fijo y documentado, igual para cualquier destino (no se deduce
del dispositivo). Solo se escribe lo que se quiere cambiar. `CopyEngine.Create()` y
`engine.Copy(@"D:\Series", to: [@"E:\", @"G:\"])` ya funcionan sin configurar nada.

| Ajuste | Por defecto |
|---|---|
| `SharedRam` (discos compartidos) | 512 MB (el `ProcessRAM` de Xpress) |
| `Read.Isolated(maxRam)` | 200 MB por destino (99 × 2 MB, como Xpress) |
| `KeepFreeRam` | 1 GB libre para el sistema (el `FreeRAM` de Xpress) |
| `Source.Chunk` | 7 MB |
| `Source.MaxParallelReads` | 1 |
| `Read` | `Shared()`, con un retraso máximo de 64 MB |
| `Read.Isolated()` | trozo de 2 MB |
| `WriteMode` | `Buffered` (`Unbuffered` se activa a mano) |
| `Verify` | `Size` |
| `.xpart` + renombrado | activado |
| `SlowTargetPolicy` | `Wait` |
| `Structure` | `KeepFolder` |
| `SkipIdentical` | activado; mismo tamaño y fecha ±100 s |
| `Resume` | `Restart` |
| Reintentos / watchdog | 2 / 60 s |
| Prioridad | el orden actual de Xpress |

### Puntos de extensión (solo interfaces)
- `ITargetDriver`
- `ISourceReader`
- `IPriorityStrategy`
- `IJobJournal`
- `IFileFilter` (omitir o sobrescribir)
- `IVerifier`: ninguno, tamaño o xxHash.

## Paquetes
- `Xpress.Engine.Copy`: el core multiplataforma con todo lo anterior.
- `Xpress.Engine.Copy.Windows`: escritura sin caché con memoria alineada y espacio libre exacto.
- Más adelante, fuera del engine: un driver MTP (un `ITargetDriver` más). La detección de
  dispositivos no forma parte del engine.
- `Xpress.Engine.Copy.Sample`: copiador de consola de unas 100 líneas que demuestra la API.

## Mejoras de raíz respecto al motor actual
| Hoy en el Copier | En el engine |
|---|---|
| `Acquire()` después de `WriteAsync` (carrera en `FileChannel.cs:43-46`) | Se reserva la referencia antes de publicar el trozo |
| `await` secuencial por canal: el destino lento frena a todos al agotar la RAM | Un solo lector por origen con deuda del lento, pagada en serie (validar con benchmark) |
| Lectura compartida para discos y aislada para memorias y teléfonos, decidida por tipo de dispositivo dentro del motor | Se mantienen los dos modos; los elige quien usa el engine por destino |
| Ficheros "completados" sin flush, corruptos si se retira el USB | Se escribe `.part` y se renombra; flush y verificación opcionales |
| `TryDequeue` borra la cabeza de la cola al cancelar | Cancelación por id de transferencia |
| Hash SHA256 de 32 bits recalculado como identidad | Id estable por transferencia |
| Pausa por sondeo, CTS nuevo por trozo | `PauseGate` asíncrono, tokens por nivel |
| NO_BUFFERING con arrays no alineados | `NativeMemory.AlignedAlloc` |
| Bucle de escritura triplicado (Disk, Memory, Cell) | Un pipeline de escritura (alimentado por el lector compartido o por uno aislado) más drivers |
| Toasts, voz y ViewModels dentro del motor | Solo eventos |

## Fases (solo el engine)
| Fase | Contenido | Criterio de terminado |
|---|---|---|
| E0 (esta semana) | Documentos de estudio y diseño | Páginas revisadas y aprobadas |
| E1 | Esqueleto, un origen a un destino, API, eventos | Tests verdes con carpetas temporales |
| E2 | Fan-out a N destinos, pool de buffers, desacople del lento | Test con destino lento simulado: los rápidos no se frenan |
| E3 | Control: pausa, cancelar fichero, prioridades, destinos y ficheros en vivo | Tests de cada operación en plena copia |
| E4 | Robustez: `.part`, reintentos, watchdog, journal y reanudar, verificación | Test de corte a mitad y reanudación |
| E5 | Rendimiento: driver Windows sin caché, agrupar ficheros pequeños, presupuesto de RAM | Benchmark igual o mejor que el Copier actual con el mismo set |
| E6 | Ejemplo de copiador de consola | Alguien sin contexto crea un copiador con el README |

## Fase E0: qué se hace al aprobar
1. Guardar la página del estudio, ya validada, en `docs/copy-engine/estudio-copier.html`.
2. Crear `docs/copy-engine/diseno-engine.html` con:
   - la potencia a conservar;
   - los principios;
   - la API de ejemplo;
   - el diagrama de arquitectura interna;
   - los puntos de extensión;
   - la tabla de mejoras;
   - las fases.
3. No se toca código ni el changelog.

## Referencias, la fuente de la verdad que hay que estudiar en cada fase
- `Xpress.Suite.Copier/Application/Models/Process/Readers/ReaderProcess.cs`: prioridades, fan-out
  y watchdog.
- `.../Writers/WriterProcess.cs` y `DiskWriterProcess.cs`: escritura sin caché o con buffer,
  errores y reintentos.
- `.../Channels/FileChannel.cs` y `SectionFile.cs`.
- `Xpress.Suite.Core/Constants/CoreConstants.cs`: `ChunkConstants`.
- `Xpress.Suite.Copier/Application/Helpers/FileScanHelper.cs`: reglas de omitir o sobrescribir.

## Verificación
- E0: el usuario revisa las dos páginas en el navegador.
- E1–E6:
  - `dotnet test` con carpetas temporales;
  - destinos lentos simulados mediante un driver con retardo;
  - benchmark del mismo set de ficheros contra el Copier actual en Windows.

## Estructura de destino (hecho) y lo que queda

Hecho: los seis modos del Copier (`Structure`: Preserve, KeepFolder, OnlyFiles, CustomFolder,
NoStructure, TopFolder), una estructura por destino (`CopyOptions.StructureOf`, el cliente decide
por categoría) y «solo ficheros» en una tirada (`CopyOptions.OnlyFiles`, el clic derecho del Copier,
que respeta la Carpeta personalizada). La tabla validada está en `tests/Xpress.Engine.Copy.Tests/StructureTests.cs`.

Siguiente paso (no son copias, son operaciones aparte, solo para discos):
- **Directorios vacíos** (`TREE_DIRECTORY` en el Copier): crear solo el árbol de carpetas.
- **Estructura con ficheros de 0 KB** (`STRUCTURE_FILE_0`): árbol con los ficheros vacíos, como catálogo.
