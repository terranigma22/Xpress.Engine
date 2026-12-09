# Xpress Engine: reglas para agentes

Solución `Xpress.Engine`: los motores de Xpress Suite, limpios y multiplataforma. Hoy tiene el de
copia (`src/Xpress.Engine.Copy`); después vendrá el del Converter (`Xpress.Engine.Convert`).
Alrededor, lo que todo cliente necesita y el engine no hace por principio: dispositivos
(`Xpress.Engine.Devices`) y el puente HTTP/pipe para interfaces no .NET (`Xpress.Engine.Host`,
con su ejecutable `xpress-engine-server`). Las muestras (`samples/Xpress.Engine.Desktop`) son una
interfaz que podrá servir a los dos motores.

## Motor de copia (`Xpress.Engine.Copy`)

Motor de copia multi-destino, extraído del Copier de Xpress Suite. Su objetivo: que cualquiera
pueda crear un copiador escribiendo solo su interfaz, con la potencia de Xpress y sin cuellos
de botella.

- Diseño completo: `docs/diseno-engine.html`.
- Estudio del motor original: `docs/estudio-copier.html`.
- Plan aprobado: `docs/plan-engine.md`.

Léelos antes de cambiar el comportamiento del engine.

Toda comunicación con el usuario es en español. Los nombres de código y los mensajes de
excepción van en inglés o en español, según el fichero que se toque; los comentarios, en
español.

## Estructura

| Carpeta | Qué es |
|---|---|
| `src/Xpress.Engine.Copy` | El engine (`net11.0`), sin dependencias externas: solo BCL |
| `src/Xpress.Engine.Devices` | Dispositivos para cualquier app .NET: detección (tipo, bus, identidad) por sistema detrás de `IDeviceProvider`, `DeviceWatcher`, el auto-enganche `DeviceAttacher` y los celulares por MTP (Windows) con su driver `MtpTargetDriver` |
| `src/Xpress.Engine.Platform` | Lo de cada sistema que el núcleo no lleva: la papelera (`RecycleBin.Default`) para mover |
| `src/Xpress.Engine.Host` | Librería ASP.NET para UIs no .NET: endpoints (`app.MapXpressEngine()`), DTO, ajustes, «Hoy», sesiones guardadas y pipe (`services.AddXpressEngine()`) |
| `src/Xpress.Engine.Server` | Ejecutable fino `xpress-engine-server` sobre el Host: puerto, proceso padre, pipe y modo demo |
| `tests/Xpress.Engine.Copy.Tests` | Tests de integración, xunit v3, con carpetas temporales reales |
| `tests/Xpress.Engine.Devices.Tests` | Auto-enganche y vigilancia con un proveedor falso (sin discos reales) |
| `tests/Xpress.Engine.Platform.Tests` | La papelera de Linux en carpetas temporales |
| `tests/Xpress.Engine.Host.Tests` | El host en Kestrel con ajustes temporales y dispositivos falsos |
| `samples/Xpress.Engine.Desktop` | Solo la UI de Tauri; arranca `xpress-engine-server` |
| `docs/` | Diseño y estudio |

Dentro del engine, una carpeta por área (mapa completo en `docs/arquitectura.md`):
- `CopyEngine.cs` en la raíz es la fachada; cada área tiene su parcial `<Área>/CopyEngine.<Área>.cs`.
- Los servicios con estado propio (`MemoryManager`, `ReconnectMonitor`, `ExplorerService`,
  `TelemetryService`…) reciben sus dependencias por constructor e interfaces, nunca el engine entero.
- Las piezas enchufables están en `Abstractions/` y se pasan con `EngineServices`.
- Namespaces: lo público en `Xpress.Engine.Copy`, lo interno en `Xpress.Engine.Copy.Internal`,
  sea cual sea la carpeta.

## Principios (no negociables)

1. **El engine no sabe qué es un dispositivo.** Nada de WMI, letras de unidad, USB, teléfonos ni
   tipos de disco. Recibe rutas (o drivers) y copia. Detectar, expulsar y formatear son features
   del cliente.
2. **El engine no decide cómo tratar un destino.** Lectura compartida o aislada, modo de
   escritura, verificación y RAM se configuran en `TargetConfig` y `EngineOptions`.
   El engine ejecuta exactamente lo configurado. No mide, no deduce y no cambia nada en silencio.
   Si una configuración es imposible, lanza un error claro al añadirla.
3. **Potente pero fácil por defecto.** Todo tiene un valor por defecto fijo, documentado y
   pensado para PCs modestos. `CopyEngine.Create()` y
   `engine.Copy(origen, to: [destinos])` deben funcionar sin configurar nada. Al añadir un
   ajuste: siempre con valor por defecto, y se actualiza la tabla de "Valores por defecto" de
   `docs/diseno-engine.html`.
4. **La seguridad manda.** Ante cualquier duda, se copia el fichero entero.
   - Se escribe en `.xpart` y se renombra solo cuando está completo y verificado.
   - Un fichero con su nombre final siempre está completo.
   - Excepción configurable: los pequeños en `SmallFileCopy.Direct` (por defecto) no se aseguran en
     el disco uno a uno, como en la suite; con `Shared`, sí. El rendimiento manda: una regla que lo
     frena se convierte en un ajuste, no se impone.
5. **Un solo lector por volumen de origen, y temporal.** El engine lo crea al llegar el primer
   fichero de ese volumen y lo quita al quedarse sin trabajo; no es un dispositivo ni se registra.
   Todas las lecturas compartidas de ese volumen pasan por su lector
   compartido. Ningún escritor compartido lee el origen por su cuenta, salvo los ficheros pequeños
   con `SmallFileCopy.Direct` (por defecto): cada disco compartido copia él mismo los suyos, como
   la suite. Los teléfonos y las memorias aisladas tienen su propio lector y escritor por diseño, y
   nunca usan la copia directa.
6. **Tamaño de trozo.** En modo compartido lo fija `EngineOptions.SharedChunk`, uno para todos los destinos.
   Solo un destino aislado tiene el suyo (`Read.Isolated(chunk)`).
7. **Sin UI dentro del engine.** Ni toasts, ni sonidos, ni ViewModels, ni `Dispatcher`, ni
   estáticos globales ni service locator. El engine solo publica eventos y snapshots.

## Invariantes que nunca se rompen (los comprueba `StressTests`)

- Nunca hay dos transferencias activas hacia el mismo fichero de destino.
- Un volumen de origen nunca tiene dos lectores vivos ni dos lecturas compartidas a la vez (las
  copias directas de pequeños van aparte, una por destino).
- `Copy` y `job.Add` nunca bloquean: encolan y vuelven.
- Lectores y escritores aislados desaparecen al quedarse sin trabajo.
- Un destino pausado nunca frena a los demás.
- Todo trabajo termina (`Completion`), también si se cierra el engine a mitad.
- Al terminar no queda ningún `.xpart`, la RAM vuelve a 0 y no quedan transferencias activas.
- Todo fichero con su nombre final es idéntico al origen.
- Un destino desconectado nunca gasta reintentos ni pierde su sesión; nunca se reengancha a un
  dispositivo sin certeza (marca de sesión, o identidad con todas las claves comunes iguales más
  ficheros ya completados presentes). Ante la duda, no se reengancha y se avisa.
- El engine nunca crea la raíz de un destino: si no existe, el dispositivo no está.
- Un origen movido solo se borra cuando todos sus destinos lo tienen completo y verificado y nadie
  más lo va a leer; ante la duda, se queda.
- **Los contadores de un destino dicen lo que hay en el dispositivo** (ficheros, bytes, %): lo
  entregado en la sesión que sigue allí más lo pendiente. Si algo entregado se borra (desde la app o
  desde fuera), deja de contar; si vuelve a copiarse, cuenta otra vez, pero **una ruta nunca se cobra
  dos veces en la sesión** (vuelve como recopia). Los contadores cuadran con el disco sea cual sea el
  orden en que lleguen el borrado y la copia. La velocidad media es de sesión: el tiempo en pausa o
  sin trabajo no cuenta, pero tampoco la reinicia.
- El núcleo no lleva código de una sola plataforma (P/Invoke, APIs de Windows): eso va a
  `Xpress.Engine.Copy.Windows`.

Cualquier cambio en el engine pasa la batería completa varias veces seguidas antes de darse por
bueno.

## Reglas de código

- **Buffers:** se fija el contador de referencias de un bloque **antes** de publicarlo
  (`Block.SetReferences`). Todo bloque alquilado se libera exactamente una vez por destino.
  Cualquier camino de error o cancelación debe vaciar los canales y liberar.
- **Candados:** nunca se cancela un token (`Cancel()`), se libera un semáforo (`Release()`) ni
  se completa una tarea sin `RunContinuationsAsynchronously` **con un candado cogido**. Quien
  espera puede continuar en ese mismo hilo; si necesita otro candado, los dos hilos se bloquean
  (ya pasó: cuelgues intermitentes en `StressTests`). Se decide bajo el candado y se dispara
  fuera de él, como en `PauseGate`, `CopyEngine.Kick` y `CopyEngine.CancelAll`. Orden de
  candados: uno propio puede coger el del núcleo dentro, nunca al revés; con el del núcleo cogido
  solo se cogen candados hoja (explorador, índice, pool).
- **Esperas:** pausa con `PauseGate` y esperas con `CancellationToken`; nada de sondeo con
  `Task.Delay` en los bucles de copia. Única excepción: la reserva de RAM libre del sistema
  (`KeepFreeRam`).
- **Asincronía:** nada de `async void`, ni `.Result` / `.Wait()`, ni `Task.Run` envolviendo
  código que ya es asíncrono. Toda tarea lanzada se espera en algún sitio.
- **Errores:** ningún `catch` vacío. Un error de un fichero se convierte en reintento
  (`FileRetrying`) o en fallo (`FileFailed`). Nunca tumba el engine ni a los demás destinos.
- **Estado compartido:** las colas y los estados de transferencia se tocan solo bajo
  `CopyEngine.Sync` (el candado de `EngineState`), y los contadores de bytes con `Interlocked`.
- **Identidad:** una transferencia se identifica por su `Id`, nunca por un hash de la ruta.
- **API pública:** cualquier cambio a la API pública actualiza el "Ejemplo mínimo" de
  `docs/diseno-engine.html` si le afecta.
- **Escala:** nada bajo `CopyEngine.Sync` crece con el cuadrado de lo que hay en cola. Elegir
  un fichero, la lista de trabajo y la foto se piden cada poco con decenas de miles en cola: un
  recorrido por cada fichero dentro de otro recorrido congela la copia y la UI. Las colas van
  agrupadas por origen (`TransferQueue`); `ListScaleTests` lo vigila (ver `docs/rendimiento.md`).
- **Rendimiento:** antes de declarar una mejora de rendimiento, se mide con un test
  (`PerformanceTests`, `ListScaleTests`) o en la app con una copia real. No se acepta "debería ser
  más rápido".

## Fases

E1 (núcleo) es la fase actual. Quedan para fases posteriores, así que **no se implementan
sin pedirlo**:
- la política de deuda del destino lento (`SlowTargetPolicy.Debt`);
- la reanudación por puntos de control (`Resume.Checkpoint`);
- la escritura sin caché (`Unbuffered`, en un paquete `Xpress.Engine.Copy.Windows`);
- las lecturas en paralelo por origen (`MaxParallelReads`);
- la verificación por hash;
- más allá de copiar al celular por MTP (M2, hecho): su explorador, leer de él y MTP en macOS o Linux
  (`docs/diseno-moviles.md`, M3 en adelante).

## Verificar antes de dar algo por terminado

```bash
dotnet build Xpress.Engine.slnx
```

```bash
dotnet test tests/Xpress.Engine.Copy.Tests
```

```bash
dotnet test tests/Xpress.Engine.Devices.Tests && dotnet test tests/Xpress.Engine.Host.Tests && dotnet test tests/Xpress.Engine.Platform.Tests
```

- Los tests usan carpetas temporales reales y comprueban el contenido byte a byte.
- Todo comportamiento nuevo lleva su test: copia, cancelación, pausa, errores, valores por
  defecto.
- Un test que falla no se borra ni se salta para que pase.

## Commits

- Formato: `feat|fix|refactor|test|docs(scope): descripción en español` (máx. 72 caracteres),
  línea en blanco y una lista de puntos con guion.
- Scopes: `engine`, `tests`, `docs`.
- Commit o push solo cuando el usuario lo pida.
