# Plan: deshacer

> Escrito para el motor de antes del corte del 23-12-2026: las rutas y los nombres de clases pueden no existir ya. Repasarlo antes de hacerlo.

Estado: **solo diseño**. No se implementa hasta que se pida.

## Qué se puede deshacer

| Acción | Deshacer | Cómo |
|---|---|---|
| Una tirada (copia) | Sí | Se cancela lo pendiente de ese trabajo (cancelar es real: espera a que suelte su `.xpart`) y se quita de cada destino **solo lo que esa tirada creó** y sigue idéntico (tamaño y fecha), más las carpetas que se queden vacías. Es `RemoveDroppedAsync` acotado al trabajo. |
| Renombrar en el explorador | Sí | Se renombra de vuelta si el nombre viejo sigue libre. |
| Nueva carpeta | Sí | Se quita si sigue vacía. |
| Una tirada que sobrescribió ficheros | En parte | Lo nuevo se quita. Lo sobrescrito ya no existe: no se recupera, y se dice. |
| Borrar sin papelera (memorias, teléfonos) | No | No hay de dónde recuperarlo. La app lo avisa antes de borrar. |
| Mover | En parte | Si el origen fue a la papelera, se puede devolver desde ella; si no, no. |
| Sincronizar / espejo | No | Fuera de alcance. |

## Motor

- Cada trabajo guarda lo que **creó** en cada destino: ruta, tamaño, fecha y si existía antes (y en ese caso, que se sobrescribió). Ya se sabe al completar cada fichero (`OnCompleted`) y al saltar idénticos (lo saltado no se toca al deshacer).
- `CopyJob.UndoPlan()` → como `RemovalPlan`, pero con lo creado por ese trabajo: `Remove`, `Overwritten` (no se puede deshacer), `Different` (cambió después: se queda), `Folders`.
- `CopyJob.UndoAsync(plan)` → cancela lo pendiente, espera y borra lo del plan; los contadores bajan como con cualquier borrado (`ForgetDelivered`).
- Las acciones del explorador (renombrar, nueva carpeta) devuelven un `UndoToken` con lo necesario para volver atrás. El motor no guarda historial: lo guarda el cliente.
- Ante la duda, no se borra: lo que no coincide se queda y se informa.

## Host y app

- El host guarda una pila de lo deshacible por sesión (las últimas N acciones) y expone `POST /api/undo`.
- La app: Cmd/Ctrl+Z y un aviso «Deshacer» tras cada tirada, renombrado o carpeta nueva. Antes de deshacer una tirada se muestra el plan (cuántos ficheros, qué no se puede deshacer).

## Tests

- Deshacer una tirada a medias: nada en cola, nada en disco de esa tirada, sin `.xpart`, contadores a cero.
- Un fichero que cambió después de copiarse se queda.
- Lo que ya estaba antes (saltado por idéntico) se queda.
- Renombrar y deshacer; nueva carpeta y deshacer.
