# Memoria del motor

Este documento fija cómo reparte y devuelve la RAM el motor (`src/Xpress.Engine.Copy`). Nace de
un caso real: copiando a varios discos, al terminar todos menos uno, el proceso
`xpress-server-engine` seguía alto en el Administrador de tareas aunque el engine mostrara una cifra
pequeña. La cifra del engine es contabilidad; la del sistema es la real.

## Qué es real y qué es contabilidad

| Número | Qué mide | Dónde se ve |
|---|---|---|
| Working set / memoria privada | Páginas que el proceso tiene de verdad | Administrador de tareas, `Process` |
| Heap vivo tras un GC completo | Objetos alcanzables | `GC.GetTotalMemory(false)` |
| Commit / `TotalCommittedBytes` | Memoria comprometida por el CLR | `GC.GetGCMemoryInfo()` |
| `SharedRamInUse` / `SharedRamCapacity` | Bytes **reservados** en el presupuesto | `EngineSnapshot` |
| `SharedRamRetained` | Bytes de búferes libres guardados en el pool | `EngineSnapshot` |

`SharedRamInUse` no es RAM del proceso: es una cuota lógica. El proceso puede tener más memoria
(estructuras, LOH, páginas del runtime) o menos (páginas no residentes). Por eso el engine publica
también los números del proceso en `health`.

## Dos modos: `MemoryMode`

El modo decide **qué hace el lector compartido cuando un destino va lento a mitad de fichero**. Es
la única diferencia de comportamiento; el resto de la memoria (devolución, GC, búferes) es común.

### `MemoryMode.Bounded` (por defecto)

Es la disciplina del Copier de la suite, aplicada al motor:

- Cada destino tiene una **cola acotada por fichero**.
- Capacidad en bloques:
  - si el fichero cabe en la RAM libre (`disponible − KeepFreeRam`) y `LimitRam` está apagado →
    el fichero entero (`ceil(file.Length / SharedChunk)`);
  - si no cabe, o `LimitRam` está activo → `ceil((ProcessRam + ExtraRam) / SharedChunk)`.
  - nunca más de lo que cabe en el presupuesto total (`SharedRam / SharedChunk`), que por defecto
    es toda la RAM que puede usar la copia.
- Si el fichero **cabe** en la RAM libre y `LimitRam` está apagado, se encola entero y el lector
  sigue con el siguiente fichero sin esperar a ese destino.
- Si **no cabe**, o `LimitRam` está activo, la cola es `ProcessRam + ExtraRam` y el lector
  **espera** en el carril del destino más lleno (`await WriteAsync`). Un destino lento frena a los
  demás destinos **de ese fichero**, igual que el Copier.
- La RAM es predecible; el disco compartido más lento marca el ritmo cuando un fichero no cabe
  entero.

### `MemoryMode.Throughput`

Es el comportamiento anterior:

- La cola de cada destino **no tiene tope**; el lector nunca espera a un destino (`TryWrite`).
- Solo limita el presupuesto compartido (`SharedRam`).
- Los destinos rápidos se adelantan a los lentos.
- La RAM puede subir hasta el presupuesto. Es una opción consciente, no el defecto.

Los destinos aislados (memorias USB y celulares, `Read.Isolated`) no cambian: tienen su propio
lector y su propio presupuesto, y no compiten por el compartido.

## Ajustes

Todo es configuración; ningún valor va escrito a mano en el motor.

| Ajuste | Qué es | Defecto | Rango |
|---|---|---|---|
| `SharedRam` / `SharedRamMb` | Presupuesto total del reparto compartido (`null`/`0` = automático) | Automático: RAM total − `KeepFreeRam` | 0 (auto) – RAM del sistema |
| `ProcessRam` / `ProcessRamMb` | RAM por destino para aceptar otro fichero | 512 MB | 256–4096 MB |
| `ExtraRam` / `ExtraRamMb` | Margen extra para sumarse a una lectura | 256 MB | 0–1024 MB |
| `KeepFreeRam` / `FreeRamGb` | RAM del sistema que la copia nunca ocupa | 1 GB | 0–8 GB |
| `LimitRam` | Fuerza `ProcessRam` aunque el fichero quepa y activa el tope a mitad de fichero | apagado | — |
| `MemoryMode` | `Bounded` (Copier) o `Throughput` | `Bounded` | — |

`SharedRam` se fija al crear el engine (el presupuesto no cambia de tamaño en caliente). El resto
se puede cambiar en marcha, como en el Copier.

`SharedRam` es un techo sobre la suma de todos los destinos: el presupuesto es uno solo y los
destinos rentan de él. **En Avanzado, por defecto es automático**: toda la RAM que ve el runtime
menos `KeepFreeRam`. No se reserva de golpe; solo acota lo que la copia puede llegar a usar. Así un
equipo con mucha RAM no queda limitado a una cifra fija, y uno pequeño sigue protegido por
`KeepFreeRam`.

En `Bounded` los topes por dispositivo son los que de verdad mandan; el techo automático solo evita
pasarse de la RAM física. En `Throughput`, donde las colas no tienen tope, el techo automático es la
red de seguridad. También se puede fijar a mano un valor menor (o mayor, hasta la RAM del equipo)
para limitar el pico; el antiguo máximo de 4 GB ya no existe.

### Tres niveles de memoria

Los niveles los define el engine (`MemoryPresets`), no el cliente: la app y la API solo piden un
`MemoryPreset` y reciben los valores ya resueltos para la RAM del equipo.

| | Básico | Intermedio | Avanzado |
|---|---|---|---|
| Pensado para | PC de ~4 GB | PC de ~8 GB | más de 8 GB |
| Modo | `Bounded` | `Throughput` | libre |
| Techo global | 2 GB | 4 GB | automático o manual |
| RAM por dispositivo | 512 MB | 512 + 512 MB | libre |
| Limitar RAM | Sí | No | libre |
| Reserva del sistema | 1 GB | 1 GB | libre |

El techo de Básico e Intermedio se recorta a `RAM total − reserva` en equipos pequeños y nunca baja
del trozo compartido. Básico es el valor por defecto. El engine recomienda un nivel según la RAM
detectada (~4 GB → Básico, ~8 GB → Intermedio, más de 10 GB → Avanzado), pero solo avisa: no cambia
nada por detrás. Avanzado no impone valores y usa los ajustes explícitos.

## Ciclo de vida de la memoria

1. **Reservar por capacidad real, no por bytes útiles.** El presupuesto reserva el tamaño del
   búfer que se va a usar (clase de tamaño), no solo los bytes leídos. Así una cola de ficheros
   pequeños no puede multiplicar la memoria real por la diferencia entre el bloque y el fichero.
2. **Búferes por clases de tamaño.** El pool guarda búferes de tamaño potencia de dos hasta
   `SharedChunk` (y `SharedChunk` exacto). Los trozos finales de fichero y los ficheros pequeños
   se reutilizan; dejan de crear basura LOH por fichero.
3. **Presión mientras hay trabajo.** Cada 5 s, si lo retenido en el pool supera lo que está en uso
   y supera 64 MB, se vacía el pool y se devuelve al sistema con un GC completo y compactación del
   LOH. No se espera a que el engine entero esté ocioso.
4. **Reposo.** Sin bloques en uso durante 2 s: pool vacío y GC completo con compactación del LOH.
   El núcleo no lleva código de una sola plataforma: volcar el working set de Windows queda para el
   paquete `Xpress.Engine.Copy.Windows`.
5. **Un destino que termina** suelta sus búferes; el pool global los reutiliza o los devuelve en el
   siguiente mantenimiento, aunque otro destino siga copiando.

## Qué se publica

`EngineSnapshot` añade `SharedRamRetained` (búferes libres en el pool) junto a
`SharedRamInUse` / `SharedRamCapacity`. El servidor de ejemplo publica además, en `/api/health` y
`/api/snapshot`, la memoria real del proceso: working set, memoria privada, heap tras GC y commit.
Así quien embebe el motor puede ver la verdad sin depender de una interfaz.

## Verificación

- **Tests automáticos del motor:** cola acotada en `Bounded` (un destino lento no pasa de su cuota),
  `Throughput` conserva el adelantamiento, reutilización de trozos finales y pequeños, devolución de
  RAM con un destino aún copiando, y `SharedRam` automático por defecto.
- **En vivo:** Windows y macOS con `XPRESS_DEMO_MBPS` / `XPRESS_DEMO_READ_MBPS`, midiendo el
  proceso real (Administrador de tareas / `ps`), no solo la cifra del engine.

## Lo que no cambia

- La E/S: un lector por volumen, bloques compartidos por referencia, escritura `.xpart` + rename.
- Las reglas de entregas, borrados, reemplazos, movimientos e historial (`arquitectura.md`).
- La portabilidad: nada de WPF ni WMI. El volcado del working set es opcional y solo en Windows.
