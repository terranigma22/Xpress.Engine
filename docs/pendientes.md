# Pendientes del motor

## Watcher de dispositivo (raíz recursiva)

Hoy solo hay watchers por carpeta abierta (`CopyEngine.Watch` + `FolderWatch`): sirven para
refrescar lo que se está viendo, no para saber qué cambia en el resto del dispositivo. Por eso un
borrado o una copia hechos fuera, en una carpeta que nunca se ha abierto, son invisibles.

Pendiente: un `FileSystemWatcher` por destino sobre `target.Root` con
`IncludeSubdirectories = true`, que avise de altas, bajas y cambios esté o no abierta esa carpeta.

- El evento `Deleted` trae la **ruta**, no el tamaño. Con la ruta basta: si el fichero estaba en el
  índice se conoce su tamaño y tipo; si no, se registra igual con lo que se sepa.
- Al recibir un borrado: quitarlo de «entregado», anotar «Borrado fuera de la app» en el historial
  del día y marcar la carpeta padre para refrescar recuentos.
- Al recibir un alta o un cambio: marcar la carpeta padre para releerla (y detectar copias hechas
  fuera).
- Cuidados: límites del watcher recursivo en volúmenes grandes y de red (búfer insuficiente →
  evento de error → reescanear). No confundir lo que escribe el propio engine (ventana de
  `_ownWrites` / `_ownLive`).
- Lo importante: actuar sobre la ruta del evento, sin depender de que la carpeta estuviera
  indexada. El índice solo hace falta para el tamaño y el tipo.

## Cancelación en dispositivos lentos (fase 1.4)

Decisión del usuario: **cancelar espera siempre a que la cancelación sea real**. Lo que la app muestra
es lo que hay en el dispositivo: nada de dar por cancelado y seguir escribiendo o borrando por detrás.

Medido en macOS sobre una memoria FAT32 lenta (trozo aislado de 2 MB): cancelar tarda 1,4–3,8 s.
Cerrar y borrar el `.xpart` son milisegundos; la espera es la escritura en curso, que macOS bloquea
mientras dura el volcado periódico (16 MB, cada uno 2,5–3,3 s en esa memoria). Volcar en paralelo a
la escritura no lo evita (la escritura se bloquea igual) y se descartó.

El volcado cada 16 MB se queda fuera de Windows: sin él, el progreso llega al 100 % y espera al final
todo lo pendiente, y cerrar un fichero cancelado grabaría cientos de MB.

En Windows (tamaño final fijado al abrir) el `.xpart` se deja vacío antes de cerrarlo, para que FAT32 no
rellene con ceros el resto: **falta medirlo en Windows**.

## Velocidad de escritura en macOS

Aparcado a propósito: el límite (~1–2 MB/s con `fsync`) está en el camino de escritura de macOS,
no en el disco; en Windows con el mismo bloque se obtienen ~12 MB/s. No bloquea. Se retomará si
molesta en uso real.

## Drivers de destino: lo que aún no pasa por `ITargetDriver`

`ITargetDriver` ya lleva la escritura (`.xpart`, volcado, verificar, fecha, renombrar, abortar), la
sonda, la marca de sesión, el espacio libre, omitir idénticos al planificar (`Stat` en lote, fuera
del candado), la prueba de identidad al reenganchar, los parciales que quedaron y lo restaurado del
diario que ya está completo. Lo demás sigue en el sistema de ficheros y solo está disponible si el
driver declara `FileSystem` (si no, se rechaza con `DriverNoFileSystem`):

- **Explorador e índice** (`Explorer/*`): listar, buscar, vigilar, crear, renombrar y borrar; el
  índice de fondo, los borrados y copias hechos fuera, y el espacio total del dispositivo
  (`ExplorerService.Browse` usa `DriveInfo`). Fase M3 (móviles) / R4 (remoto): `List`, `Rename`,
  `Delete` en el driver.
- **Mover** (`Jobs/CopyEngine.Move.cs`): comprueba en disco que cada destino tiene el fichero completo
  antes de quitar el origen (`IsComplete` con rutas completas). Debe pasar a `Stat` del driver de
  cada pierna (`MoveLeg` ya guarda el destino y la ruta relativa).
- **Diferencias, Espejo y Sincronizar** (`Planning/SyncPlanner.cs`) y **quitar tirando**
  (`Planning/CopyEngine.Remove.cs`): recorren y borran en el destino.
- **Diario**: guarda la raíz como texto; al restaurar crea drivers de carpeta. Un destino con otro
  driver vuelve cuando el cliente lo registra (`AddTarget(driver)`, por su marca).
- **Raíz como URI**: hoy la raíz de un driver tiene que ser una ruta absoluta (el engine compone las
  rutas de destino con `Path.Combine` y las usa como clave). Un `mtp://serie/almacenamiento` necesita
  que `Transfer` guarde la ruta relativa y que la clave de destino no pase por `Path.GetFullPath`.
- **`Resume.Checkpoint`**: no existe aún en `TargetConfig`. Cuando llegue, exigirá
  `WritesAtOffset` y se rechazará en `AddTarget` igual que `Unbuffered`.
