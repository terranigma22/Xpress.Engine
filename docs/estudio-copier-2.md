# Estudio del Copier (2): qué más llevar al engine

Tres análisis del código del Copier de la suite (`Xpress.Suite.Solution`):
1. modos de copia y selección;
2. lectores, escritores y fiabilidad;
3. historial, cobros y estadísticas.

Las rutas son del repositorio de la suite. Principio que no cambia: **el engine no sabe de
dispositivos** (ni USB ni tipos). Lo que depende del dispositivo lo decide el cliente.

## Lo que el engine ya hace mejor que el Copier

| Tema | Engine | Copier |
|---|---|---|
| Escritura | `.xpart` + renombrado | Escribe en el nombre final (`WriterProcess.cs:724-860`) |
| Origen que cambia | Se detecta y se recopia | No se detecta; si se encoge, deja ceros al final y lo da por bueno |
| Bloques compartidos | Contador fijado antes de publicar | Lo incrementa después de meterlo en el canal (`FileChannel.cs:62-64`): posible corrupción |
| Destino lento | Se suelta y se reengancha | Un canal lleno frena a todos (`ReaderProcess.cs:761-771`) |
| Errores definitivos | Sin quemar reintentos | Solo trata el 1392 (chkdsk) y el 0x70 |
| Recopias | Nunca cuentan dos veces | Igual (el mismo `FileMetadata` pasa a COMPLETED una vez) |
| Desconexión | Pausa forzada + marca de sesión | Espera en bucle; identidad por GUID de volumen, que cambia al formatear |

## Puntos con matiz (decididos con el usuario)

- **Identidad del fichero.** El mismo fichero tirado desde orígenes distintos es el mismo fichero.
  - **Regla: nunca se cobra dos veces.** Una ruta del dispositivo cuenta como una sola entrega por
    sesión, aunque se reemplace (otra fecha, otro tamaño u otro origen).
  - **Fallo del engine que hay que arreglar:** el registro de entregados usa ruta + tamaño + fecha,
    así que reemplazar con otra fecha cuenta como entrega nueva.
  - En el Copier la identidad es `PathNoRoot` sin mayúsculas (`FileMetadata.cs:436-450`), hasheada
    a 32 bits.
- **Ficheros de 0 bytes:** pasan a ser una opción general del engine. Por defecto se descartan, como
  en el Copier (`FileScanHelper.cs:138-160`).

## Propuesta por prioridad

### P0: datos fiables para cobro y estadísticas, y seguridad de los datos

1. ✅ **Identidad del fichero** (hecho): el registro de entregados se indexa solo por la ruta del
   destino; un reemplazo actualiza el registro y nunca suma. Tests en `RecopyTests`.
2. ✅ **Ficheros de 0 bytes** (hecho): `EngineOptions.CopyEmptyFiles`, desactivada por defecto.
   Cada fichero vacío se omite con el motivo «fichero vacío», nunca en silencio. Tests en
   `EmptyFileTests`.
3. **Eventos de sesión completos.** Equivalen a lo que el Copier guarda en `Session`, `SessionFile`
   e `InitialRegister`:
   - **Alta y baja del destino**, con motivo: desconectado, expulsado, formateado o manual. Hay un
     fallo del Copier que no conviene repetir: al formatear crea una sesión nueva sin cerrar la
     anterior.
   - **Fin de tirada por destino:** entregados, bytes, acumulado de la sesión y resultado. Es el
     momento en que el Copier llama a `SessionPay`.
   - **`FileSkipped` con motivo tipado:** ya estaba, duplicado, sin espacio, demasiado grande o
     excluido. En el Copier «ya estaban» no queda registrado.
   - **La app persiste y calcula el cobro.** El engine no persiste. En el Copier, el cobro se calcula
     sobre los COMPLETED acumulados de la conexión (`DevicePayment.cs`, `Payments.cs`).
4. **Durabilidad:** vaciar la caché del `.xpart` antes de renombrarlo. En el Copier «Completado» no
   garantiza que los datos estén en el dispositivo (no hay `FlushFileBuffers`). Es la condición para
   «expulsar al terminar».
5. **Límites puestos por el cliente con error tipado:** tamaño máximo por fichero (por ejemplo 4 GiB
   en FAT32) y reserva de espacio. El Copier excluye sin avisar (`ScanResult.cs:45-56`).
6. **Verificación opcional:** hash calculado mientras se lee (xxHash3) y relectura del destino. El
   Copier no verifica nada.

### P1: paridad con el Copier

7. **Reglas de exclusión** iguales en origen y destino, con una lista por defecto útil:
   `Thumbs.db`, `desktop.ini`, `$RECYCLE.BIN`, `System Volume Information`, `.DS_Store`. El `noCopy`
   del Copier no funciona: compara con `EndsWith` sobre la ruta completa y no sirve para carpetas.
8. **Modos de tirada:** Normal, Espejo, Eliminar diferencias y Sincronización (mueve lo renombrado
   por nombre y tamaño).
   - En el Copier: `HddDeviceProcess.cs:114-285` y `DeviceProcessViewModel.cs:1932-2009`.
   - Hay que mejorarlos: comparar con la estructura real (el Copier asume STRUCTURE), hacer un plan
     en seco antes de borrar, ofrecer papelera y no heredar el modo en Matrices.
9. **Operaciones de cola:** quitar de la cola, reordenar en todos los destinos (en el Copier solo en
   memorias) y deshacer lo copiado a partir del origen (el Ctrl al soltar).
10. **Estructuras especiales:** directorios vacíos y ficheros de 0 KB
    (`WriterProcess.cs:247-346`), sin borrar ficheros reales distintos.
11. **Prioridad automática del lector:** primero el destino al que le quedan menos bytes, el de
    mayor % o el más rápido (`ReaderProcess.cs:773-845`). Ficheros pequeños como relleno o agrupados.

### P2: después

12. **Reanudar ficheros grandes** desde la última posición confirmada.
13. **Cambiar o ayudar lector**, comprobando tamaño y fecha. El Copier solo comprueba `File.Exists`.
14. **Saneado de nombres no válidos**, con una política que pone el cliente.
15. **Mover dentro del mismo volumen.**
16. **«Continuar» y Matrices**, como capa por encima del engine.

### Cosas del cliente o la app, no del engine

- tarifas, cobro, «pagado», turnos y usuarios;
- alias, ocultar y tipo personalizado;
- expulsar al terminar;
- test de memorias falsas;
- puerto o regleta USB;
- formatear y reparar.

## Fallos del Copier que no hay que portar

- Ctrl+borrar procesa dos veces las memorias y usa la selección global
  (`DeviceProcessViewModel.cs:2464-2498`).
- `FileTypes` nunca se rellena.
- `ExcludePaths` no filtra la copia.
- Las Matrices heredan el modo de tirada activo.
- `ReorderFiles` está vacío en disco, celular y red.
- Los modos de tirada comparan con O(n·m).
- Los errores se tragan con `catch {}`.
- La cifra de cobro que se guarda tras quitar ficheros o cambiar el tipo incluye ficheros no
  completados.

## Orden propuesto

Primero el P0, en el orden de la lista: identidad, 0 bytes, eventos, durabilidad, límites y
verificación. Cada punto lleva sus tests y se confirma antes de implementarlo.
