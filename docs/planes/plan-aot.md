# Opinión: ¿llevar el motor a NativeAOT?

> Escrito para el motor de antes del corte del 23-12-2026: las rutas y los nombres de clases pueden no existir ya. Repasarlo antes de hacerlo.

## Contexto
Estudio de `NATIVEAOT-VS-RUST.md` centrado solo en AOT, más una pasada por el código del motor.
No hay cambios que hacer: es una opinión.

## Veredicto
Sí, pero distinguiendo dos cosas que el documento mezcla:

1. **Motor AOT-compatible** (`IsAotCompatible=true` en `Xpress.Engine.Copy.csproj`): hacerlo ya y
   dejarlo fijo. Es barato (4 ficheros con JSON) y blinda el motor como librería: cualquier cliente
   que quiera publicar AOT podrá, y los analizadores impiden que entre reflexión sin darse cuenta.
2. **Servidor publicado AOT** (`PublishAot` en `Xpress.Engine.Server`): es una decisión de
   distribución, no del motor. Gana tamaño, arranque y RAM; no gana velocidad ni quita el sidecar.
   Vale la pena tras el spike, pero el coste está en el Host (~80 anónimos), no en el motor.

## Lo que el documento acierta
- Motor sin reflexión, sin NuGet, `LibraryImport`, `CreateSlimBuilder`, `InvariantGlobalization`.
- JSON del motor: `Journal.cs`, `History.cs`/`FileHistorySink.cs`, `CopyPipe.cs` → un
  `JsonSerializerContext` interno y `JsonStringEnumConverter<T>`.
- Los tests corren en JIT: hace falta un smoke test del binario publicado.
- AOT no mejora la copia (I/O-bound) ni quita el proceso aparte.

## Matices que yo añadiría
- **Satélites de idioma: menos riesgo del que pinta.** Hasta donde sé, el SDK pasa los
  ensamblados satélite al compilador AOT y `ResourceManager` los encuentra. Hay que verificarlo
  (día 1 del spike), pero no lo pondría en rojo; el plan B del generador de `Texts` es razonable.
- **Se pierde Dynamic PGO.** AOT compila sin perfil de ejecución; en el camino caliente con
  miles de ficheros pequeños (elegir fichero, snapshot, `TransferQueue`) el coste por fichero puede
  subir algo. No es I/O: hay que medir 3.000/10.000 pequeños contra el JIT actual (criterio ±10 %
  del spike) y no asumir "igual".
- **`GC.Collect` agresivo de `BlockPool.ReleaseToSystem`** funciona igual en AOT (mismo GC);
  comprobar en el spike que la RSS baja igual tras copiar.
- **`ITargetDriver` y demás interfaces no se pierden**: los drivers se pasan por código, no se
  cargan DLL en caliente. Lo único perdido es un sistema de plugins por carpeta, que no existe.
- **Depuración en producción**: volcados y trazas de un binario AOT son más pobres; mantener el
  publish JIT un release como respaldo (el documento ya lo dice) es importante.

## Objetivo real: un binario consumible para quien haga su copiador
Tres formas de consumir el motor, según quién sea el usuario:

| Usuario | Qué recibe | Papel de AOT |
|---|---|---|
| App .NET | NuGet `Xpress.Engine.Copy` | Solo `IsAotCompatible` (que su app pueda ir AOT) |
| UI en cualquier lenguaje, fuera de proceso | `xpress-engine-server` + API HTTP | Binario AOT: pequeño, arranque en ms, un fichero por sistema |
| UI en cualquier lenguaje, en proceso | **librería nativa** (`.dll`/`.dylib`/`.so`) con API C | NativeAOT `NativeLib=Shared` + `[UnmanagedCallersOnly]` |

La tercera es la que el documento no contempla: **NativeAOT sí puede quitar el sidecar**.
Tauri (Rust), Swift, C++, Python… cargan la librería por FFI; sin proceso, puerto ni pipe.
Coste: diseñar una API C pequeña y estable (crear motor, copiar, pausar/cancelar, snapshot en
JSON, callback de eventos, liberar), con handles opacos y cadenas UTF-8. Límite: cada librería
AOT lleva su propio GC, así que una por proceso.

Simplificar al usuario = un paquete por sistema con: la librería nativa + `xpress_engine.h` +
el servidor AOT + la referencia HTTP. Él elige en proceso (FFI) o fuera (HTTP); no instala .NET.

## Orden que propondría
1. `IsAotCompatible` en el motor + contexto JSON interno + tests verdes (motor, días).
2. Spike del servidor AOT con host mínimo (copia, snapshot, eventos, español) y medición
   frente al JIT: tamaño, arranque, RSS, throughput con pequeños.
3. Solo si compensa: nombrar los anónimos del Host, smoke test en CI de los tres sistemas y
   cambiar el publish.

## Verificación (si se ejecuta)
- `dotnet build Xpress.Engine.slnx` sin avisos IL2xxx/IL3xxx en el motor.
- Batería de `tests/Xpress.Engine.Copy.Tests` varias veces.
- Binario AOT: copia byte a byte, contadores, textos en español, RSS y tiempos frente al JIT.
