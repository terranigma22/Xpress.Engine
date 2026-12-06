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

## Cancelación rápida en dispositivos lentos (fase 1.4)

Pendiente de medir y resolver: al cancelar, el carril espera a la escritura en curso y al `fsync`
periódico (16 MB) antes de publicar la cancelación. Idea: publicar la cancelación sin esperar al
I/O y dejar que el bloque en vuelo y el borrado del `.xpart` terminen en segundo plano, con el
engine esperándolos al cerrar (nunca dejar E/S huérfana).

## Velocidad de escritura en macOS

Aparcado a propósito: el límite (~1–2 MB/s con `fsync`) está en el camino de escritura de macOS,
no en el disco; en Windows con el mismo bloque se obtienen ~12 MB/s. No bloquea. Se retomará si
molesta en uso real.
