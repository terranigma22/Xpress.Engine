# Arquitectura del motor de copia

Este documento explica las piezas del motor (`src/Xpress.Engine.Copy`) y las reglas que no se
pueden romper. Si vas a tocar contadores, borrados o el explorador, empieza por aquí.

## Por dónde empezar a leer

| Quiero entender… | Leo |
|---|---|
| Cómo se tira una copia y se planifica | `CopyEngine.cs` (`Copy`, `RunPlannerAsync`, `Plan`) |
| Qué es un destino y su estado | `Target.cs` |
| Qué cuenta como entregado y cuántos bytes hay | `TargetDeliveries.cs` |
| Un fichero que va hacia un destino | `Internal/Transfer.cs` |
| Una tirada completa | `CopyJob.cs` |
| Cómo se lee el origen | `Internal/SharedReader.cs` (compartido), `Internal/IsolatedWorker.cs` (aislado) |
| Cómo se reparte y se devuelve la RAM | `docs/memoria.md` (`MemoryMode`, `Internal/RamBudget.cs`, `Internal/BlockPool.cs`) |
| Cómo se escribe sin dejar basura | `Internal/FileWriter.cs` |
| Cómo se decide qué copiar, omitir, mover o borrar | `Internal/Planner.cs`, `Internal/SyncPlanner.cs` |
| La lista de trabajo y «Clonar lista» | `CopyEngine.WorkList.cs` |
| El explorador y el índice del dispositivo | `CopyEngine.Explorer.cs`, `Internal/DeviceIndex.cs` |
| El historial del día | `History.cs` |
| Lo que se guarda para reanudar | `Journal.cs` |
| La foto para la interfaz | `Snapshot.cs` |

## Conceptos

- **CopyEngine**: el motor. Tiene un candado (`Sync`) que protege el estado compartido: destinos,
  transferencias y contadores. La E/S (leer, escribir, borrar) se hace fuera del candado.
- **Target** (destino): una carpeta raíz donde se copia. Tiene su configuración (compartido o
  aislado, prioridad, pausa), su conexión y su estado de sesión.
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
3. **Escribir.** `FileWriter` escribe en un `.xpart`, lo vuelca y solo entonces lo renombra a su
   nombre final. Un corte deja el `.xpart`, nunca un fichero a medias con el nombre bueno.
4. **Entregar.** Al terminar, `OnCompleted` cuenta el fichero y llama a
   `TargetDeliveries.Record`: apunta la ruta, de dónde vino, su tamaño y su fecha. Después publica
   el evento y anota la línea del historial.

Borrar y mover siguen el mismo camino: `Target.Deliveries.Forget` y `Move` son los únicos que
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

## Contadores: qué significa cada uno

En `TargetDeliveries`:

- `FilesDone` / `CompletedBytes`: lo que hay **ahora** en el dispositivo.
- `FilesTotal` / `TotalBytes`: eso mismo **más lo que falta por copiar**.
- `Sample`: unos pocos ficheros ya completados, como prueba para reconocer el dispositivo cuando
  vuelve con otra ruta.

En `Target`, fuera de las entregas: `FilesFailed`, `FilesSkipped`, `FilesDeleted`, `FilesMoved`,
recopias (`FilesRecopied`, `RepeatsOpen`) y velocidad. No son «lo que hay en el dispositivo»; son
historia de la sesión.

## Qué está verificado y qué no

- **Verificado con tests automáticos:** el motor (`tests/Xpress.Engine.Copy.Tests`). Cubre las
  reglas de conteo, borrados, recopias, movimientos, diario, explorador, desconexión y rendimiento.
- **No hay tests automáticos del servidor ni de la interfaz.** El cableado de
  `samples/Xpress.Engine.Desktop/server` se comprueba compilando y en vivo por HTTP.
- **No verificado en hardware real lento** dentro de la suite: la lentitud se simula con
  `XPRESS_DEMO_MBPS` y `XPRESS_DEMO_READ_MBPS`.
