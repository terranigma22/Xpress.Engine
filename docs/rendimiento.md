# Rendimiento con miles de ficheros

Problema visto en la app con más de 10 000 ficheros tirados a varios dispositivos:
- la UI iba a tirones y se congelaba a ratos, también la lista de destinos;
- la lista de trabajo era lentísima;
- la copia, un caos.

El Copier de la Suite no tiene ese problema.

## Dónde estaba

Se perfiló con `dotnet-trace` el test `ListScaleTests` (3 000 ficheros pequeños a 2 destinos
compartidos y 1 aislado):

| Dónde | Tiempo |
|---|---|
| `SharedReader.PickGroup`: comparar rutas para `AllTargetsReady` | 180 s de CPU |
| Hilos esperando el candado del núcleo (escritores al terminar un fichero, telemetría, foto) | 529 s |
| Planificar la tirada | 0,0 s |

**La causa era el lector compartido, no React ni el WebView:**
- En cada fichero que leía, el lector reagrupaba toda su cola por ruta de origen.
- Después, por cada grupo, volvía a recorrer la cola entera para saber si entraban todos sus
  destinos: O(n²) por fichero y O(n³) en una copia entera.
- Todo eso con el candado del núcleo cogido.

**Mientras tanto se paraba todo lo demás:**
- los escritores no podían cerrar sus ficheros;
- la foto que pinta los destinos (cada 400 ms) esperaba;
- la lista de trabajo esperaba.

Por eso se congelaba la UI entera, no solo la lista. Los «2 minutos de planificar» de la primera
medición eran esa misma espera.

## Qué se cambió, como en el Copier

**Cola por fichero de origen** (`Reading/TransferQueue.cs`)
- Como `RFileMetadata` del Copier: una entrada por fichero de origen con las transferencias de sus
  destinos, en orden de llegada.
- Añadir y quitar cuestan O(1).
- Lleva al día cuántos ficheros y bytes distintos quedan, así que la foto ya no los recalcula.

**Elegir el siguiente fichero** (`SharedReader.PickNextFile`)
- Una sola pasada por las entradas, sin reagrupar ni ordenar.
- El orden de `XpressPriority` sale de una clave comparada en el sitio; es el mismo orden que antes.
- Una `IPriorityStrategy` del cliente sigue recibiendo todos los candidatos.

**Lista de trabajo**
- La posición en la cola se calcula una vez por cola, no con `IndexOf` por fichero.
- En la UI, la lista está virtualizada, como el `ListView` del Copier: solo se pintan las filas
  visibles.
- La selección va en un `Set`.

**Sondeo de la UI**
- La foto, el registro y la lista piden la siguiente vez cuando llega la respuesta, como el
  temporizador del Copier: nunca hay dos peticiones a la vez.

**Borrados**
- Un canal por destino con un consumidor, como `DeviceProcess.deleteChannel` del Copier.
- Se pueden pedir borrados seguidos aunque otro esté en marcha: esperan su turno y se hacen en
  orden.

**Lo que no se cambió**
- La seguridad sigue igual: cada fichero se vuelca a disco antes de renombrarlo, y un fichero con
  su nombre final siempre está completo.
- El volcado por fichero no era el problema.

## Cifras

Ficheros pequeños a 2 destinos compartidos y 1 aislado, en un Mac:

| Ficheros | Copiar antes | Copiar ahora | `GetWork` antes | `GetWork` ahora |
|---|---|---|---|---|
| 1 000 | 6,4 s | 0,31 s | 1,0 ms | 0,5 ms |
| 3 000 | 162,7 s | 1,23 s | 6,0 ms | 1,6 ms |
| 10 000 | sin terminar en más de 5 min | 5,5 s | 102 ms* | 5,6 ms |

\* Medido con el lector compitiendo por el candado.

`ListScaleTests` comprueba estos límites (holgados para la CI) en cada batería.

## El historial frenaba la copia en la app

Con lo anterior arreglado, el engine solo (TUI `--bench`) copiaba 10 020 ficheros pequeños a 3
destinos en 6,5 s, pero la app tardaba 36 s. La UI ya iba fluida (120 fps, sin tareas largas):
la lentitud estaba en el host.

**Dónde estaba** (`dotnet-trace` del servidor durante la copia)
- Abrir el `.xpart` sumaba 43 s, y cerrar y renombrar, 35 s: operaciones que solas cuestan 0,2 ms.
- Mientras, `FileHistorySink` volcaba el historial con `Flush(flushToDisk: true)` en cada lote. En
  macOS eso es `F_FULLFSYNC`, que vacía la caché del disco entero: toda la E/S del disco esperaba.
- El registro del día (`EventFeed`) escribía línea a línea con `AutoFlush`, con el candado cogido.
- El volcado de cada fichero copiado no era el problema: el engine ya usa `fsync` en macOS
  (`Writing/Sync.cs`) y cuesta 0,03 ms por fichero.

Medido aparte (10 000 ficheros pequeños con `.xpart`, `fsync` y renombrado):

| Caso | Ficheros/s |
|---|---|
| Solo la copia | 4 719 |
| Con el historial volcando con `F_FULLFSYNC` a la vez | 369 |
| Con el historial escribiendo sin volcar | 4 582 |

**Qué se cambió**
- El historial escribe cada lote en cuanto llega, pero lo manda al dispositivo como mucho una vez
  por segundo (`FileHistorySink.SyncEvery`), con `fsync` como los ficheros copiados. Un apagón
  pierde, como mucho, el último segundo del historial; nunca la copia.
- El diario de sesión también vuelca con `fsync` (ya se escribía como mucho cada `JournalDelay`).
- El registro del día se escribe en segundo plano, por lotes y en el mismo orden que en memoria.
  Exportar espera a que esté todo escrito (`EventFeed.FlushAsync`).

**Cifras en la app** (10 020 ficheros, 262 MB, 3 destinos en el mismo disco): de 36 s a 8 s.
`HistoryTests.The_history_does_not_slow_down_copying_many_small_files` lo vigila: con el código
anterior, 4,7 s con historial frente a 0,6 s sin él.
