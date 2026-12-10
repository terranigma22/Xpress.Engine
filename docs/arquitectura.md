# Arquitectura del motor de copia

Este documento explica las piezas del motor (`src/Xpress.Engine.Copy`) y las reglas que no se
pueden romper. Si vas a tocar contadores, borrados o el explorador, empieza por aquí.

## Proyectos alrededor del motor

El engine no sabe qué es un dispositivo ni tiene interfaz. Lo que todo copiador necesita además
va en proyectos aparte, para no reescribirlo en cada cliente:

| Proyecto | Para quién | Qué lleva |
|---|---|---|
| `src/Xpress.Engine.Devices` | Cualquier app .NET (WPF, Avalonia, la TUI) | `IDeviceProvider` con un proveedor por sistema (`Platforms/`: Windows, macOS, Linux; lo de una sola plataforma vive ahí), `DeviceInfo` (tipo por bus, nunca por tamaño; identidad), `DeviceWatcher` (conexiones y desconexiones), `DeviceAttacher<TDevice>` (auto-enganche: activa lo que aparece, reintenta al volver a enchufar, recrea la carpeta de trabajo borrada) con su `IAttachPolicy<TDevice>` y una `DefaultAttachPolicy`, y `DevicePaths` |
| `src/Xpress.Engine.Platform` | Cualquier app .NET que mueva a la papelera | `RecycleBin.Default` (`IRecycleBin` del sistema): Windows (`SHFileOperation` con deshacer), macOS (`NSFileManager trashItemAtURL`) y Linux (papelera freedesktop). Lo de una sola plataforma que el núcleo no lleva |
| `src/Xpress.Engine.Host` | UIs no .NET (Tauri, Electron, web) | `services.AddXpressEngine(o => …)` (opciones: proveedor de dispositivos, `EngineServices`, por defecto con la papelera del sistema para mover) y `app.MapXpressEngine()`; `Endpoints/` (`/api/…`), `Models/` (DTO), `Services/` (ajustes, dispositivos de la app con nombres y tipo a mano, «Hoy», sesiones guardadas, registro, foto, explorador), `Hosting/` (arranque y cierre del engine, pipe de la shell) |
| `src/Xpress.Engine.Server` | La app de escritorio | El ejecutable `xpress-engine-server [--port 5199] [--parent pid] [--pipe [nombre]]`: proceso, vigilancia del padre y modo demo (`XPRESS_DEMO_MBPS`) |
| `samples/Xpress.Engine.Desktop` | — | Solo la UI de Tauri; en desarrollo compila y arranca `src/Xpress.Engine.Server` |

`XPRESS_ENGINE_SETTINGS` apunta los ajustes (y con ellos el diario, el historial y el registro) a
otra carpeta: es lo que usan los tests del Host y las pruebas con un servidor aparte.

## Por dónde empezar a leer

| Quiero entender… | Leo |
|---|---|
| La API y cómo se tira una copia | `CopyEngine.cs` (fachada), `Abstractions/ICopyEngine.cs` |
| Cómo se planifica una tirada | `Planning/CopyEngine.Planning.cs` (`RunPlannerAsync`, `Plan`), `Planning/Planner.cs` |
| Sincronizar, mover y borrar antes de copiar | `Planning/CopyEngine.Sync.cs`, `Planning/SyncPlanner.cs` |
| Qué es un destino y su estado | `Targets/Target.cs` (cara pública), `Targets/TargetWork.cs` (lo que lleva el núcleo) |
| Qué cuenta como entregado y cuántos bytes hay | `Delivery/TargetDeliveries.cs` |
| Un fichero que va hacia un destino | `Core/Transfer.cs` |
| Colas, cancelar y despertar | `Core/CopyEngine.Queue.cs` |
| Empezar, completar, reintentar o fallar un fichero | `Core/CopyEngine.Lifecycle.cs` |
| Una tirada completa | `Jobs/CopyJob.cs` |
| Cómo se lee el origen | `Reading/SharedReader*.cs` (compartido), `Reading/IsolatedWorker.cs` (aislado), `Reading/ReaderRegistry.cs`; sus colas, agrupadas por fichero de origen, en `Reading/TransferQueue.cs` |
| Rendimiento con miles de ficheros | `docs/rendimiento.md`, `ListScaleTests` |
| Cómo se reparte y se devuelve la RAM | `docs/memoria.md`, `Memory/MemoryManager.cs`, `Memory/RamBudget.cs`, `Memory/BlockPool.cs` |
| Cómo se escribe sin dejar basura | `Abstractions/ITargetDriver.cs` (el contrato), `Writing/FileSystemTargetDriver.cs` (el de serie), `Writing/PartFiles.cs` (cómo lo pide el engine) |
| Desconexión, reconexión y marca de sesión | `Devices/ReconnectMonitor.cs`, `Devices/SessionMarkerService.cs`, `Devices/CopyEngine.Devices.cs` |
| La lista de trabajo y «Clonar lista» | `Jobs/CopyEngine.WorkList.cs` |
| Mover: cuándo se quita un origen | `Jobs/MoveLedger.cs` (decide), `Jobs/CopyEngine.Move.cs` (comprueba y quita), `EngineState.SourceUsers` (quién puede leer aún cada origen) |
| El explorador y el índice del dispositivo | `Explorer/ExplorerService*.cs`, `Explorer/DeviceIndex*.cs` |
| Velocidad, ETA y el pulso del engine | `Telemetry/TelemetryService.cs`, `Telemetry/TargetSpeed.cs`, `Telemetry/SpeedSamples.cs` |
| El historial del día | `History/History.cs`, `History/HistoryLog.cs` |
| Lo que se guarda para reanudar | `Journal/Journal.cs`, `Journal/SessionJournal.cs`, `Journal/CopyEngine.Journal.cs` |
| La foto para la interfaz | `Telemetry/Snapshot.cs`, `Telemetry/CopyEngine.Snapshot.cs` |
| Salud de los servicios de fondo | `Health/HealthMonitor.cs` |
| Piezas que el cliente puede cambiar | `Abstractions/EngineServices.cs` |
| Textos (inglés y español) y sus códigos | `Resources/Texts.cs`, `Resources/Strings*.resx`, `Events/ReasonCode.cs`, `Events/MessageCode.cs`, `Events/EngineErrors.cs` |

## Mapa de carpetas

Cada carpeta es un área. Los tipos públicos están en el namespace `Xpress.Engine.Copy` y los
internos en `Xpress.Engine.Copy.Internal`, estén en la carpeta que estén: así la API no cambia
al mover un fichero.

| Carpeta | Qué hay |
|---|---|
| raíz | `CopyEngine.cs`: la fachada (creación, `Copy`, `Clone`, pausa, cierre) |
| `Abstractions/` | Interfaces enchufables (`IClock`, `IVolumeResolver`, `IDeviceProbe`, `IFileFilter`, `IHistorySink`, `IJournalStore`, `IPriorityStrategy`, `ICopyEngine`, `ITargetDriver`), `EngineServices` y costuras internas (`IEngineIo`, `EngineTimings`) |
| `Configuration/` | Opciones públicas: `EngineOptions`, `TargetConfig`, `CopyOptions`, presets de memoria |
| `Core/` | `EngineState` (estado y candado del núcleo), `Transfer`, `PauseGate`, colas y ciclo de vida |
| `Delivery/` | `TargetDeliveries`: lo que hay en cada dispositivo |
| `Devices/` | Reconexión, marca de sesión, `TargetMarker` |
| `Diagnostics/` | Contadores de solo lectura para tests |
| `Events/` | Eventos públicos, `ReasonCode`, `MessageCode`, `EngineErrors` y `EventHub` |
| `Explorer/` | `ExplorerService`, `DeviceIndex`, `FolderWatch`, reglas de rutas |
| `Health/` | `HealthMonitor`, `BackgroundWork` |
| `History/` | Historial del día y su sumidero |
| `Jobs/` | `CopyJob`, lista de trabajo, `CopyPipe`, mover (`MoveLedger`) |
| `Journal/` | Diario de la sesión y reanudar |
| `Memory/` | `MemoryManager`, presupuestos, pool de bloques |
| `Planning/` | Planificar, sincronizar, quitar tirando, estructura |
| `Reading/` | Lectores compartido y aislado, registro de lectores, volúmenes |
| `Resources/` | `Strings.resx` (inglés, neutro) y `Strings.es.resx`; `Texts`, que los sirve por código en el idioma de `CopyEngine.Culture` (cambiable en caliente: una sola instancia por engine, pasada por constructor) y crea las excepciones con su código en `Exception.Data`; `ReasonIOException`, un error de E/S con su `ReasonCode`. Ningún texto se escribe en el código: lo comprueba `LocalizationTests` |
| `Targets/` | `Target`, `TargetWork`, identidad del dispositivo, «No caben» (`NoRoomList`, `CopyEngine.NoRoom.cs`) |
| `Telemetry/` | `TelemetryService`, velocidad, foto |
| `Writing/` | `FileSystemTargetDriver` (el driver de carpetas: `.xpart`, volcado, renombrado), escritura sin caché, `PartFiles` |

`CopyEngine` es una clase parcial: cada área tiene su trozo (`<Área>/CopyEngine.<Área>.cs`) con
la parte de la fachada que le toca. La lógica con estado propio vive en servicios aparte, que
reciben lo que necesitan por constructor e interfaces (`IReconnectHost`, `IExplorerHost`,
`ITelemetryHost`), nunca el engine entero.

## Servicios y candados

| Servicio | Qué hace | Candado |
|---|---|---|
| `EngineState` | destinos, transferencias, rutas ocupadas, ids | **el del núcleo** (`CopyEngine.Sync`) |
| `ReaderRegistry` | lectores vivos, estadísticas, lecturas a la vez | el del núcleo |
| `MemoryManager` | perfil, topes, reserva de RAM libre, devolver búferes | ninguno (lee presupuestos con el del núcleo) |
| `SessionJournal` | guardar el diario cuando toca | propio |
| `HistoryLog` | líneas del historial | el del sumidero |
| `HealthMonitor` | fallos de los servicios de fondo y reinicios | propio |
| `SessionMarkerService` | dejar y quitar la marca de sesión | el de cada destino (`TargetMarker.Lock`) |
| `ReconnectMonitor` | sondas con plazo y reenganche | propio (solo esperas de sondas) |
| `ExplorerService` | índice, carpetas vigiladas, mirar, buscar, borrar | propio, **hoja** |
| `TelemetryService` | velocidades, sonda de atasco, RAM, diario | el del núcleo para leer |

Reglas:

- **Orden fijo:** un candado propio puede coger el del núcleo dentro (diario → núcleo, marca →
  núcleo). Con el del núcleo cogido solo se cogen candados hoja (explorador, índice, pool).
  Nunca al revés.
- Se decide bajo el candado y se dispara fuera: nunca `Cancel()`, `Release()` ni completar una
  tarea con un candado cogido.
- Completar, cancelar o reencolar un fichero es una sola operación bajo el candado del núcleo:
  por eso colas, transferencias, entregas y contadores lo comparten.

## Conceptos

- **CopyEngine**: la fachada del motor. El estado compartido (destinos, transferencias y
  contadores) es de `EngineState`, con un candado (`Sync`). La E/S (leer, escribir, borrar) se
  hace fuera del candado.
- **Target** (destino): una carpeta raíz donde se copia. Tiene su configuración (compartido o
  aislado, prioridad, pausa) y su conexión. Su estado de sesión lo lleva el núcleo en
  `TargetWork`, su velocidad `TargetSpeed` y su marca `TargetMarker`.
- **Transfer**: un fichero concreto camino de un destino concreto. Guarda el origen, el destino
  final, los bytes escritos y si es una recopia.
- **CopyJob** (tirada): lo que devuelve `Copy`. Agrupa las transferencias y termina cuando no queda
  ninguna abierta.
- **TargetDeliveries** (entregas del destino): el registro de lo que hay en el dispositivo, por
  ruta, y los contadores que salen de él. Es el único sitio que toca ese diccionario.
- **Lista de trabajo** (`GetWork`): una proyección de lo que está por copiar, copiándose, fallido,
  cancelado y entregado. No guarda estado propio.
- **Historial del día** (`History`): un registro aparte, solo de añadir, con cada copia, borrado,
  movimiento y fallo. Es lo que se usa para Hoy y para cobros. No es lo mismo que las estadísticas
  del dispositivo.
- **Índice del explorador** (`DeviceIndex`): memoria de lo que hay en el dispositivo para navegar
  sin releer el disco. Opcional y con profundidad configurable.
- **Diario** (`JournalSession`): lo justo para reabrir el engine y seguir donde se quedó.

## El flujo de una copia

1. **Planificar.** `Copy` vuelve al instante: apunta la petición y un único hilo planificador
   recorre las rutas, aplica la estructura y, en Diferencias/Espejo/Sincronización, calcula qué
   mover y qué borrar antes de copiar. Cada fichero se convierte en una `Transfer`.
2. **Leer.** Un lector compartido por volumen de origen lee cada fichero una vez y reparte los
   bloques a todos los destinos compartidos. Un destino aislado tiene su propio lector para no
   frenar al resto.
3. **Escribir.** El driver del destino (`Target.Driver`; el de serie, `FileSystemTargetDriver`) escribe
   en un `.xpart`, lo vuelca y solo entonces lo renombra a su nombre final. Un corte deja el `.xpart`, nunca un fichero a medias con el nombre bueno.
4. **Entregar.** Al terminar, `OnCompleted` cuenta el fichero y llama a
   `TargetDeliveries.Record`: apunta la ruta, de dónde vino, su tamaño y su fecha. Después publica
   el evento y anota la línea del historial.

Borrar y mover siguen el mismo camino: `TargetWork.Deliveries.Forget` y `Move` son los únicos que
tocan el registro y los contadores.

## Invariantes

1. **Una ruta cuenta una vez.** En las estadísticas de un destino, cada ruta entregada es un
   fichero y un tamaño. Volver a copiarla (desde otro origen, con otra fecha o tras borrarla) no
   suma otro fichero: reemplaza su registro.
2. **Borrar descuenta.** Si un fichero deja de estar en el dispositivo —desde la app, desde fuera o
   porque lo borra Sincronización— se quita de `TargetDeliveries` y baja de ficheros y bytes
   hechos y totales. Copiar 5 y borrar uno deja 4, no 5.
3. **Reemplazar ajusta el tamaño, no suma un fichero.** Si la misma ruta se vuelve a copiar con
   otro contenido, los bytes pasan a ser los del contenido actual (delta), pero el fichero sigue
   contando uno.
4. **Mover conserva la entrega.** Renombrar un fichero o una carpeta cambia la ruta de la entrega;
   no la borra ni la vuelve a contar.
5. **El historial no se pierde.** El historial del día es aparte y solo se añade: guarda cada copia
   y cada borrado aunque las estadísticas del dispositivo ya no los cuenten. Nunca se reescribe.
6. **El diario restaura lo mismo.** Al reabrir, las entregas guardadas se restauran con sus
   contadores, de modo que las estadísticas no empiezan de cero ni se duplican.
7. **Un destino desconectado conserva su sesión.** No pierde lo entregado, no gasta reintentos y
   sigue al volver, aunque vuelva con otra ruta.
8. **Un origen movido se quita solo con certeza.** Cuando todos sus destinos lo tienen completo y
   verificado y ninguna transferencia abierta o reintentable lo va a leer. Ante la duda, se queda.

## Contadores: qué significa cada uno

En `TargetDeliveries`:

- `FilesDone` / `CompletedBytes`: lo que hay **ahora** en el dispositivo.
- `FilesTotal` / `TotalBytes`: eso mismo **más lo que falta por copiar**.
- `Sample`: unos pocos ficheros ya completados, como prueba para reconocer el dispositivo cuando
  vuelve con otra ruta.

En `TargetWork`, fuera de las entregas: «No caben» (`NoRoom`, lo que no cupo al encolar), `FilesFailed`, `FilesSkipped`, `FilesDeleted`, `FilesMoved`,
recopias (`FilesRecopied`, `RepeatsOpen`); la velocidad está en `TargetSpeed`. No son «lo que hay en el dispositivo»; son
historia de la sesión.

## Qué está verificado y qué no

- **Verificado con tests automáticos:** el motor (`tests/Xpress.Engine.Copy.Tests`). Cubre las
  reglas de conteo, borrados, recopias, movimientos, diario, explorador, desconexión y rendimiento.
- **Dispositivos y host:** `tests/Xpress.Engine.Devices.Tests` (auto-enganche y vigilancia con un
  proveedor falso) y `tests/Xpress.Engine.Host.Tests` (el host en Kestrel con ajustes temporales:
  salud, foto, ajustes y un dispositivo falso que se engancha). La detección real de discos de cada
  sistema (`Platforms/`) no tiene tests automáticos: necesita discos de verdad.
- **Papelera:** `tests/Xpress.Engine.Platform.Tests` prueba la de Linux en carpetas temporales. Las
  de Windows y macOS usan la del sistema y se prueban a mano.
- **No hay tests automáticos de la interfaz.**
- **No verificado en hardware real lento** dentro de la suite: la lentitud se simula con
  `XPRESS_DEMO_MBPS` y `XPRESS_DEMO_READ_MBPS`.
