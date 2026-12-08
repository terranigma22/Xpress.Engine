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

## Ficheros pequeños: varios a la vez sin perder la seguridad

**Problema** (prueba real en Windows): 10 900 ficheros pequeños tardaban 19:03 con la app y 7:29 con
la suite. Unos 105 ms por fichero, casi todo esperando al disco: cada fichero se asegura en el disco
antes de renombrarse, y el destino los escribía de uno en uno, así que las esperas se sumaban.

**Qué se cambió** (se mantiene `.xpart`, volcado al disco y renombrado de cada fichero)
- `TargetConfig.SmallFileWriters`: varios pequeños a la vez por destino. Lo que se solapa es la
  escritura y la espera de asegurar (`ITargetPart.SealAsync`); el renombrado va en el orden de la
  cola (cada fichero espera al anterior). Por defecto 1; la app pone 4 en discos compartidos que
  no son FAT/exFAT. Los aislados, siempre 1.
- Los pequeños (`SmallFileLimit`, 1 MB) se escriben con caché aunque el destino vaya sin ella: sin
  abrir alineado, rellenar a 4 KB y reabrir para recortar.
- Menos operaciones por fichero: las carpetas creadas se recuerdan; el tamaño y la fecha se toman y
  se ponen con el fichero aún abierto.

**Medido en la Mac** (TUI `--bench --small 10900`, SSD interno, un destino):

| Caso | Antes | Después |
|---|---|---|
| Con caché | 4,5 s | 4,2 s (1 a la vez) · 4,0 s (`--writers 4`) |
| Sin caché (`--unbuffered`) | 5,1 s | 4,2 s (1 a la vez) · 4,1 s (`--writers 4`) |

El SSD de la Mac asegura cada fichero casi gratis (`fsync`), así que aquí la ganancia es pequeña.
La que importa, la de discos lentos al asegurar, se mide en Windows con la misma prueba:
`xpress-copy-tui <origen> <destino> --bench --small 10900 [--unbuffered] [--writers 4]`.

## Cientos de miles en cola: elegir el siguiente fichero sin recorrerla

**Problema:** `SharedReader.PickNextFile` recorría toda la cola en cada fichero, con el candado
cogido: la copia crecía con el cuadrado. `ListScaleTests` con 10 000 × 3 destinos copiaba en 23 s y
con 30 000 × 3 en 208 s. Además `WorkCount`, que la foto de la app pide por cada destino, armaba una
lista y un conjunto con todo lo vivo en cada llamada.

**Qué se cambió**
- La cola (`TransferQueue`) va ordenada por la llegada más antigua de cada fichero y sabe si hay
  pedidos primero, qué destinos tienen algo y cuántas transferencias junta como mucho un fichero.
- Al elegir se corta en cuanto un fichero alcanza lo más alto posible (nada pedido primero, la
  prioridad mayor, todos sus destinos listos y su llegada más antigua): los de detrás llegaron
  después y no pueden ganarle. El orden de copia es el mismo (`PickOrderTests`).
- `WorkCount` cuenta sin armar nada.

**Medido** (`XPRESS_SCALE_FILES=N`, `ListScaleTests`, Mac):

| Ficheros × 3 destinos | Antes | Después |
|---|---|---|
| 30 000 | 208 s | 24,6 s |
| 100 000 | — | 88 s |
