# Diseño: celulares y tabletas (Android primero)

> Escrito para el motor de antes del corte del 23-12-2026: las rutas y los nombres de clases pueden no existir ya. Repasarlo antes de hacerlo.

**Estado:** M1 hecho y probado; M2 hecho en código, pendiente de probar con un teléfono real (2026-12-09).
M3, el explorador del teléfono, hecho en código (2026-12-13); falta probarlo con un teléfono real.
Lo que sigue es el diseño original. Los drivers (MTP) eran fase posterior
en CLAUDE.md: nada de esto se implementa sin aprobarlo.

Relacionado: `docs/planes/diseno-agente-remoto.md` (copiar a otros PC por la red). Ese diseño y este
comparten la misma pieza nueva del engine, `ITargetDriver`.

## Objetivo

Copiar a celulares y tabletas **Android por cable USB (MTP)** con la misma calidad que a un disco:

- escritura a trozos, con el lector aislado de siempre;
- fichero con su nombre final solo cuando está completo y verificado;
- desconexión sin gastar reintentos y reenganche seguro;
- sin la librería MediaDevices. Solo una interop mínima, propia y moderna.

Fuera de este diseño, para más adelante: iPhone y iPad (no hablan MTP), móviles por wifi (necesitan
una app propia; ver la respuesta en `diseno-agente-remoto.md`) y MTP en macOS y Linux (sección 7).

## 1. Lo que hace hoy el Copier

Estudiado en `Xpress.Suite.Copier/Application/Models/Process/Writers/CellWriterProcess.cs` y
`Application/MediaDevicesShare/` (MediaDevices, mejorada):

- **Escribe a trozos.** `Item.UploadFile` llama a `CreateObjectWithPropertiesAndData` con
  `OBJECT_SIZE` (el tamaño final), `OBJECT_PARENT_ID` y el nombre. Recibe un `IStream` y en él
  escribe los trozos que llegan por un canal (`MediaChannel`, 99 trozos de 2 MB: 200 MB, como
  `Read.Isolated` por defecto). Termina con `Flush()`, que hace `IStream.Commit`.
- **Lector propio por teléfono**, con `RandomAccess` y `ArrayPool`. Es el modo aislado del engine.
- **Un candado por dispositivo** (`Drive.MtpGate`): crear carpetas, borrar y subir nunca se cruzan.
- **Watchdog**: si no hay progreso en el plazo, cancela.
- **Renombrar** existe (`Item.Rename`, con `OBJECT_ORIGINAL_FILE_NAME`). Tiene en cuenta que el id del
  objeto puede cambiar al renombrar, y lo vuelve a buscar.

Lo que el engine corrige:

| Hoy en el Copier | En el engine |
|---|---|
| Escribe directamente con el nombre final: un cable quitado puede dejar un fichero a medias con apariencia de copiado (según el teléfono) | `.xpart` y renombrado al final, como en los discos |
| No verifica lo escrito | `Verify.Size`: se lee `OBJECT_SIZE` del objeto final |
| Al cancelar no hace `Revert`: el objeto a medias depende del teléfono | Cancelar = `IStream.Revert` (el teléfono descarta el objeto) y, si queda algo, se borra |
| `StreamWrapper.Write` copia el bloque a un array nuevo cuando `offset > 0` | Se escribe desde el bloque del pool, sin copias |
| Pausas y esperas por sondeo (`Task.Delay`) | `TargetPause` y tokens |
| Tamaño de trozo fijo del Copier | `Read.Isolated(chunk)` del perfil del cliente; el driver lo parte en múltiplos del tamaño óptimo que devuelve el teléfono |
| MediaDevices completa (contactos, servicios, SMS…) | Solo lo necesario para copiar, listar, renombrar y borrar |

## 2. Escribir a trozos en MTP

### Lo que permite MTP

- **Estándar** (`SendObjectInfo` + `SendObject`): se declara el tamaño y después se envían los datos
  **en orden, a trozos**, hasta completar ese tamaño. En Windows, WPD lo da como un `IStream`
  (`CreateObjectWithPropertiesAndData`) con `Write` y, al terminar, `Commit`. Es lo que hace el Copier.
- **No se puede** escribir en una posición cualquiera ni cambiar el tamaño declarado.
- **Extensiones de Android** (todas las versiones modernas): `SendPartialObject` (escribir desde una
  posición), `TruncateObject`, `BeginEditObject`/`EndEditObject` y `GetPartialObject64` (leer un
  tramo). Con ellas sí se puede **reanudar desde un punto seguro** (`Resume.Checkpoint`). En WPD se
  mandan como comandos MTP del fabricante (`WPD_COMMAND_MTP_EXT_EXECUTE_COMMAND_WITH_DATA_TO_WRITE`).
  Es una fase posterior (sección 8).

### Cómo escribe el driver

1. **Abrir:** resuelve la carpeta (crea las que falten bajo la raíz del almacenamiento, nunca la
   raíz) y crea el objeto `nombre.xpart` con el tamaño final declarado. Guarda el
   `optimalWriteBufferSize` que devuelve WPD.
2. **Escribir:** por cada bloque del lector aislado, `IStream.Write` directamente desde la memoria
   del bloque (fijada, sin copiarla), en tramos del tamaño óptimo. El bloque se libera al volver.
3. **Completar:** `Commit`. Si el tamaño escrito no es exactamente el declarado, no se hace `Commit`
   sino `Revert`, y es un fallo del fichero.
4. **Verificar:** lee `OBJECT_SIZE` del objeto. Si no cuadra, se borra y es un fallo (`Verify.Size`).
5. **Renombrar** a su nombre final con `OBJECT_ORIGINAL_FILE_NAME`, y volver a buscar el id si cambió.
6. **Fecha:** se intenta fijar `OBJECT_DATE_MODIFIED`. Muchos Android la ignoran y ponen la hora
   actual; el driver lo declara (sección 4, «Omitir idénticos»).

Cancelar un fichero hace `Revert` (el objeto desaparece) y, si el teléfono dejó algo, borra el
`.xpart`. Igual que en los discos: cancelar espera a que la cancelación sea real.

### Si el teléfono no admite renombrar

Algunos dispositivos MTP no dejan cambiar el nombre. El driver lo sabe al enganchar el teléfono: lee
los atributos de `OBJECT_ORIGINAL_FILE_NAME` (`WPD_PROPERTY_ATTRIBUTE_CAN_WRITE`). Si no se puede:

- el driver declara que no admite `.xpart`;
- `AddTarget` **falla con un error claro** («Este dispositivo no permite renombrar ficheros: no se
  puede copiar de forma segura»);
- no hay ajuste para escribir con el nombre final: rompería el invariante «todo fichero con su nombre
  final es idéntico al origen». Si hiciera falta para algún dispositivo, es una decisión aparte
  (pregunta abierta 6).

Todos los Android probados en el Copier deberían admitir renombrar. Hay que confirmarlo con la matriz
de teléfonos (sección 9).

### Un solo trabajo a la vez por teléfono

MTP tiene una sola sesión y una operación a la vez. Mientras se envía un fichero de 4 GB, el teléfono
no responde a nada más: ni listar, ni borrar, ni crear carpetas.

- El driver tiene **una cola por dispositivo**, con un hilo propio (WPD es COM; el hilo es MTA). Todo
  pasa por ella: es el `MtpGate` del Copier, pero como cola con prioridades y sin bloquear hilos del
  pool.
- Las operaciones cortas (listar una carpeta, borrar) **esperan a que termine el fichero en curso**,
  nunca lo cortan. El explorador enseña el índice que ya tiene y la marca «ocupado copiando».
- Varios almacenamientos del mismo teléfono (interno y tarjeta SD) comparten esa cola: son dos
  destinos, pero un solo cable.
- **La app suelta el teléfono cuando no lo usa** (`MtpDeviceProvider.IdleClose`, 2 s): con la conexión
  abierta, Windows no deja que otro programa (el Explorador) abra sus ficheros («El recurso solicitado
  ya está en uso»), aunque la app esté quieta. Durante una copia los turnos van seguidos y no se cierra.
- **Pausar un celular** es un ajuste (`TargetConfig.Pause`; en la app, «Pausar un celular (MTP)»):
  - *Al momento* (por defecto): se para en el mismo byte y sigue desde ahí, pero la subida queda
    abierta y el teléfono ocupado mientras dura la pausa.
  - *Al terminar el fichero*: acaba el que tiene en curso y suelta el teléfono; tarda más en pararse.
- Borrar, crear o renombrar en el teléfono mientras copia siempre esperan a que acabe el fichero en
  curso: MTP no deja hacerlo antes.

### Explorar el teléfono mientras copia (M3, hecho)

Como en la suite: explorar el celular para su copia, sin cortar nada.

- **Abrir el explorador** (`POST /api/targets/{id}/explore`, `ExplorerSessions` en el host) pausa
  todos los almacenamientos del teléfono con `Target.Pause(PauseAt.NextFile)`: el fichero en curso
  termina entero y no empieza otro. Al cerrarlo (`DELETE`, o 20 s sin vistazos) siguen solos. Solo se
  reanuda lo que se pausó así: lo pausado a mano se queda, y pausar o seguir a mano mientras se
  explora manda sobre el explorador.
- **Mirar una carpeta** (`MtpTargetDriver.Browse`): con el teléfono libre, en vivo. Subiendo un
  fichero, lo último que se vio de esa carpeta (`MtpPhone.SeenAt`, una caché por ruta que llena
  también la copia y sobrevive a reabrir la conexión), con su hora. Si nunca se vio,
  `ReasonCode.TargetBusy` con el fichero en curso: el host da 409 y la interfaz espera y reintenta.
- **Crear, renombrar y borrar** van por la cola de acciones del destino en el host
  (`DeleteService.EditAsync`): si no acaban en 400 ms, quedan pendientes, la lista los enseña
  atenuados y se hacen en orden en cuanto el teléfono queda libre. Renombrar solo dentro de la misma
  carpeta (MTP no mueve). Borrar una carpeta usa `DeleteWithRecursion`.
- Renombrar o borrar una carpeta olvida sus ids y los de dentro (`Lease.ForgetTree`): la copia
  siguiente no escribe en un id que ya no existe.
- Abrir un fichero del teléfono o mostrarlo en el Finder no está: sería leer de él (M4).

## 3. El engine: `ITargetDriver`

La misma pieza que necesita el agente remoto. En resumen:

- Un destino tiene un driver. El de serie es el de hoy (`FileWriter` sobre el sistema de ficheros) y
  tiene que pasar la batería completa sin cambios.
- El driver declara sus **capacidades**: escribir a trozos (sí), escribir en una posición (no; sí con
  las extensiones de Android, más adelante), `.xpart` y renombrar, fijar la fecha, `Unbuffered` (no),
  `Verify.Hash` (no al principio).
- Una configuración imposible se rechaza en `AddTarget` con un error claro. Por ejemplo,
  `Read.Shared()` hacia un teléfono es posible pero desaconsejado; `Unbuffered` o `Resume.Checkpoint`
  hoy son imposibles.
- `Root` deja de ser siempre una ruta: un teléfono es `mtp://<serie>/<almacenamiento>/`. Todo lo que
  hoy lee la raíz directamente (sonda, marca de sesión, espacio, explorador, mover) pasa por el
  driver. Hay que inventariarlo antes de empezar (es la misma lista que en el diseño del agente).

Perfil del cliente para un teléfono, como el Copier: `Read.Isolated(2 MB)`, `Buffered`,
`Verify.Size`, `Resume.Restart`.

## 4. Lo que cambia en las reglas del engine

### Desconexión y reenganche

- **Desconexión:** el teléfono desaparece (cable quitado), WPD devuelve «dispositivo no conectado»,
  o salta el evento de dispositivo quitado. El driver lo traduce a `ReasonCode.TargetUnavailable` y el
  destino pasa a Desconectado **sin gastar reintentos**, como un disco.
- **Teléfono bloqueado o en modo «Solo cargar»:** el teléfono aparece pero sin almacenamientos. Es
  «no está»: si estaba copiando, desconexión. La UI dice «Desbloquea el teléfono y elige
  Transferencia de archivos».
- **Cuelgue:** si una escritura no vuelve en el plazo del watchdog (60 s), el driver llama a
  `IPortableDevice.Cancel()` para soltar la operación y lo trata como desconexión. Nunca deja un hilo
  bloqueado para siempre.
- **Al volver:** el `.xpart` que quedó (si el teléfono no lo descartó) se borra y el fichero se copia
  entero (`Resume.Restart`).
- **Marca de sesión:** `.xpress-session` en la raíz del almacenamiento, por MTP. Funciona igual que
  en una memoria.
- **Identidad:** `mtp-serial` (número de serie del teléfono), `storage` (id del almacenamiento) y
  `pnp` (id del dispositivo en Windows). Hay teléfonos baratos que salen de fábrica con la misma serie
  (`0123456789ABCDEF`). Las reglas de siempre lo cubren: sin la marca y con dudas, no se reengancha.

### Omitir idénticos

`SkipIdentical` compara tamaño y fecha (±100 s). En un teléfono que no guarda la fecha, nunca habría
dos ficheros iguales.

Hoy el Copier, en los celulares, solo mira que exista un fichero con ese nombre
(`FileScanHelper.GetCellFilesToCopy`, un `FileExists` por fichero). Con el engine eso no basta: un
fichero a medias que dejó otro programa con el nombre final se daría por copiado.

Propuesta: el driver declara si guarda la fecha. Si no la guarda, el perfil «teléfono» del cliente
usa **nombre y tamaño**. Es igual de rápido (sale del mismo listado de la carpeta, en lote, no un
`FileExists` por fichero) y más seguro que solo el nombre. El engine no cambia la regla por su
cuenta: la elige el cliente para ese destino.

### Escala

Resolver una ruta en MTP es ir carpeta a carpeta por ids. El driver guarda una caché de ids por
dispositivo (el Copier usa hasta 5000), que vacían los eventos de objeto añadido, quitado o
renombrado. `Stat` siempre en lote por carpeta, fuera de `CopyEngine.Sync`.

### Contadores

Un fichero cuenta como entregado solo tras renombrar. El progreso avanza con lo que ha aceptado
`IStream.Write`. Lo borrado en el teléfono desde fuera (desde el propio teléfono) lo detectan los
eventos de WPD, como el vigilante de carpetas en un disco.

## 5. Detección: `MtpDeviceProvider`

En `Xpress.Engine.Devices/Platforms/Windows`, un `IDeviceProvider` más, que se suma con
`DeviceProvider.Combine`:

- Lista con `IPortableDeviceManager` y se queda con los que tienen protocolo MTP y al menos un
  almacenamiento (como `MtpDeviceManager` del Observer).
- Un `DeviceInfo` por almacenamiento: `Kind = Phone`, `Bus = Usb`, etiqueta (`Almacenamiento
  interno`, `Tarjeta SD`), modelo (fabricante + nombre), espacio total y libre, identidad (arriba).
- `List()` nunca espera al teléfono: un teléfono que tarda en responder se sondea en segundo plano,
  como `NetworkShareProvider`.
- Llegada y salida por los eventos de dispositivo; el sondeo queda de respaldo.

## 6. La interop propia (sin MediaDevices)

Paquete `Xpress.Engine.Mtp` (o dentro de `Xpress.Engine.Copy.Windows`, a decidir), solo Windows,
sin dependencias. COM con **generadores de código de .NET** (`[GeneratedComInterface]` y
`StrategyBasedComWrappers`): sin reflexión, apto para AOT y recortado.

Lo mínimo (unas 15 interfaces de las más de 30 de MediaDevices):

| Pieza | Para qué |
|---|---|
| `IPortableDeviceManager` | Listar dispositivos, nombre, fabricante |
| `IPortableDevice` | Abrir, cerrar, `Cancel`, eventos (`Advise`) |
| `IPortableDeviceContent` | Listar hijos, crear carpeta, `CreateObjectWithPropertiesAndData`, borrar |
| `IPortableDeviceProperties` | Leer y fijar propiedades (nombre, tamaño, fecha) y sus atributos |
| `IPortableDeviceCapabilities` | Almacenamientos y comandos admitidos |
| `IPortableDeviceValues`, `IPortableDeviceKeyCollection`, `IPortableDevicePropVariantCollection` | Pasar propiedades y listas |
| `IEnumPortableDeviceObjectIDs` | Recorrer carpetas |
| `IPortableDeviceEventCallback` | Objeto añadido o quitado, dispositivo quitado |
| `IStream` (de la BCL) | Escribir el fichero a trozos, `Commit`, `Revert` |
| `PROPVARIANT` | Un `struct` propio con lo necesario (texto, enteros, fecha, GUID) |

Se deja fuera todo lo que no es copiar: contactos, SMS, servicios, iconos, recursos que no son el
fichero.

## 7. Otros sistemas

- **macOS:** no tiene MTP. La opción seria es **libmtp** (biblioteca nativa, LGPL) por P/Invoke. Hay
  que instalarla o distribuirla con la app, y macOS tiende a quedarse el teléfono con procesos como
  `ptpcamerad`. Es una fase aparte, después de medir Windows.
- **Linux:** libmtp, igual. gvfs o `jmtpfs` montan el teléfono como carpeta, pero son lentos y poco
  fiables para copias grandes. No se usan como camino principal.
- Hasta entonces, en macOS y Linux los teléfonos no salen como destino.

## 8. Fases

| Fase | Contenido | Toca el engine | Terminado cuando |
|---|---|---|---|
| **M0** | Este documento | No | Revisado y aprobado |
| **M1** | Interop WPD mínima y `MtpDeviceProvider`: los teléfonos salen en la lista con su tipo, almacenamientos, espacio e identidad. Sin copiar. | No | Prueba manual con teléfonos reales (lista, bloqueado, «Solo cargar», quitar cable); tests del proveedor con un WPD falso. **Hecho** (`Platforms/Mtp`, 7 tests). Probado con un teléfono real en Windows el 8-12-2026: sale en Dispositivos |
| **M2** | `ITargetDriver` en el engine (driver de serie sin cambios) y `MtpTargetDriver`: escritura a trozos en `.xpart`, `Commit`/`Revert`, verificar tamaño, renombrar, cola por dispositivo, desconexión, marca, watchdog con `Cancel` | **Sí** | Batería completa varias veces seguidas. Un **MTP falso en memoria** que se comporta como un teléfono (solo en orden, tamaño declarado, id que cambia al renombrar, `Revert`, cable quitado a mitad, cuelgue) pasa los tests de copia, cancelación, pausa, desconexión y `StressTests`. Prueba manual con la TUI y `--bench` frente al Copier con el mismo set. **Hecho en código** (9-12-2026): `ITargetDriver` ya estaba en el engine (con `FakeMtpDriver`); `MtpTargetDriver` en `Xpress.Engine.Devices` sobre WPD (`WindowsMtp.cs`), un candado por teléfono (`MtpPhone`) con watchdog, y el host engancha los celulares como destino. 7 tests con un teléfono falso a nivel de WPD (`MtpTargetDriverTests`). **Falta la prueba con un teléfono real en Windows** y el `--bench`. |
| **M3** | Explorador del teléfono (listar, renombrar, borrar), mover hacia el teléfono, regla de omitir idénticos sin fecha, eventos de cambios hechos desde el teléfono | Sí | Tests con el MTP falso y prueba manual. **Explorador hecho en código** (13-12-2026): `ITargetBrowser` en `MtpTargetDriver`, caché de lo visto, pausa entre ficheros al explorar y acciones en cola (sección 2). Falta la prueba con un teléfono real, mover hacia el teléfono, omitir idénticos sin fecha y los eventos del teléfono. |
| **M4** | Extensiones de Android: `Resume.Checkpoint` con `SendPartialObject`, y el teléfono como **origen** (`ISourceReader` con `GetPartialObject64`) | Sí | Tests de corte y reanudación con el MTP falso; prueba con teléfonos reales |
| **M5** | macOS y Linux con libmtp | No (solo el driver) | Por definir |

M2 y la fase R3 del agente remoto comparten `ITargetDriver`: se hace una vez, con los dos casos en
mente. Conviene empezar por el teléfono, que es el caso que ya existe en el Copier.

## 9. Riesgos

- **Cada fabricante a su manera.** Samsung, Xiaomi, Motorola, Pixel y los baratos responden distinto a
  renombrar, fechas, tamaños óptimos y cancelaciones. Matriz de pruebas mínima: 4–5 marcas, con
  tarjeta SD, Android 10 a 15.
- **Renombrar que cambia el id** (ya visto en el Copier): el driver siempre vuelve a buscar el objeto.
- **`Revert` que no descarta:** algunos dejan el objeto a medias. Por eso se escribe en `.xpart` y el
  driver lo borra.
- **Teléfono que se cuelga** a mitad de `Write`: `IPortableDevice.Cancel()` más el watchdog. Si ni así
  vuelve, se suelta el hilo de ese teléfono y se trata como desconexión.
- **Rendimiento:** el MTP de Windows tiene su propio techo (a menudo 20–40 MB/s). No se promete nada
  sin medir con `--bench` frente al Copier.
- **COM en .NET moderno:** los generadores de COM son recientes. Si algún caso no lo cubren, se usa
  `ComWrappers` a mano, sin volver a la interop clásica.

## Preguntas abiertas

1. Respondida: el Copier copia bien de velocidad a los celulares, sin cifras anotadas. La referencia
   del `--bench` se mide con el Copier y el mismo teléfono y set de ficheros antes de M2.
2. Respondida: el Copier solo comprueba que exista el nombre. Propuesta: nombre y tamaño (sección 4).
3. ¿La interop va en un paquete propio (`Xpress.Engine.Mtp`) o en `Xpress.Engine.Copy.Windows`?
4. ¿Interesa M4 (reanudar desde un punto y leer del teléfono) o basta con copiar hacia él?
5. ¿macOS y Linux con teléfonos son necesarios, o Windows basta para el uso real?
6. Respondida en parte: el teléfono que usas deja renombrar. Se confirma con la matriz de teléfonos en
   M2. Si apareciera alguno que no deja, se rechaza con un error claro (sección 2).
