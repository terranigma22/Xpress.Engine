# La API de `Server`

La única puerta a los motores, también para quien programa en .NET: `xpress-engine-server` escucha solo en este equipo
(`http://127.0.0.1:5199`). El contrato exacto está en [`src/Xpress.Engine.Server/openapi.json`](../src/Xpress.Engine.Server/openapi.json),
que sale del código. Para pedir copias desde un script, también está [el pipe de la shell](pipe.md).

## Usarlo desde otro proyecto

Se usa el binario, no el código: cada etiqueta `vX.Y.Z` publica en su release un `xpress-engine-server-<triple>[.exe]` por sistema
(Windows x64, macOS Apple Silicon e Intel, Linux x64), autocontenido (no pide .NET instalado), más `openapi.json` y `SHA256SUMS`
(`.github/workflows/release.yml`).

```bash
gh release download vX.Y.Z -R terranigma22/Xpress.Engine -p "xpress-engine-server-*" -p openapi.json -p SHA256SUMS
```

- Se fija la versión en el proyecto que lo usa: subir de versión es un cambio a propósito.
- Los nombres son los que espera Tauri en `externalBin`, como lo lleva la demo.
- Se arranca con `xpress-engine-server [--port 5199] [--data carpeta] [--parent pid] [--ffmpeg carpeta] [--ntfs-tables]`; con `--parent`, se cierra solo al
  cerrarse quien lo lanzó. Sin `--ffmpeg`, busca FFmpeg en la carpeta `ffmpeg` que tenga al lado y, si no, el del sistema. `--ntfs-tables`, en [Discos NTFS](#discos-ntfs).
- Para que solo le conteste a tu app, ponle una clave al azar en la variable de entorno `XPRESS_ENGINE_KEY` al arrancarlo, nueva cada
  vez, y mándala en cada petición en la cabecera `X-Api-Key` (en el canal `/live`, también vale `?key=`). Sin la variable, contesta a cualquier programa
  de este equipo. A una página web de fuera no le contesta nunca. El pipe de la shell no la pide: lo protege el sistema, solo para tu usuario.
- Se le habla solo por HTTP. Los tipos del cliente se generan de `openapi.json` (la demo: `node scripts/api-types.mjs`).

## Las reglas

1. **Una carpeta por función, un fichero por ruta.** En ese fichero están su ruta, su petición, su respuesta, su validación y su lógica.
2. **Una función no llama a otra.** Lo que necesitan varias tiene un dueño en `Shared/`, y se le pregunta.
3. **La API no decide nada de la copia:** traduce, pide al motor o al explorador y contesta.
4. **Contrato:** todo bajo `/v1`, y lo de copiar bajo `/v1/copy`: el prefijo sale de la carpeta del módulo. Tipos con nombre, nunca objetos anónimos ni los del motor (salvo sus listas de opciones, como `mirror` o `sync`). `openapi.json` sale del código,
   y una prueba falla si cambia sin querer. De él se generan los tipos de la app.
5. **Una sola respuesta para todo**, el `Result`: `{ ok: true, data }`, o `{ ok: true }` si no hay nada que dar, o
   `{ ok: false, error: { code, message } }`. La app mira `ok` y decide por `code`; `message` es el texto traducido.
   Si es un dato de la petición, `error.fields` dice cuál y qué le pasa: `{ "paths": "Falta." }`.
   200 si va bien; 400 petición mal hecha, 401 falta la clave, 403 lo pide una página web que no es de este equipo, 404 no existe, 409 ahora no se puede, 500 algo que nadie previó, 503 el dispositivo no está o no contesta.
   La única excepción es el canal `/live`: sus avisos van sin envolver.
6. **Lo que tarda no hace esperar:** contesta con su id, y se sigue por el canal.
7. **Fechas en UTC, tamaños en bytes, tiempos en milisegundos.** El formato lo pone la app.

## Las rutas

Las de abajo van sin su prefijo: `POST /copies` es `POST /v1/copy/copies`.

### Seguir lo que pasa

| Ruta | Qué hace |
|---|---|
| `GET /live` | El canal (Server-Sent Events): primero la foto entera; después, solo si algo cambia, la foto nueva y lo que pasó. Como mucho un aviso cada 400 ms |
| `GET /snapshot` | La foto una vez, para quien no quiera el canal |
| `GET /history/{día}` | El resumen de un día («Hoy») |
| `GET /health` | Si está vivo y sano |

Si el canal se corta, al volver se manda una foto nueva: la pantalla queda bien sin recuperar nada.

En la foto, `moving` son los orígenes que unas copias se están llevando: se quitarán cuando sus destinos los tengan. Lo que se mueve pegando va en `operations`.

### Copiar

| Ruta | Qué hace |
|---|---|
| `POST /copies` | Tirar rutas a unos destinos: copiar, diferencias, espejo, sincronizar o mover |
| `POST /copies/preview` | Qué haría, sin tocar nada |
| `GET /copies/{id}` · `POST /copies/{id}/paths` · `DELETE /copies/{id}` | Cómo va, añadirle rutas, cancelarla |
| `POST /copies/clone` | Dar a unos destinos lo mismo que tiene otro |
| `DELETE /files/{id}` | Cancelar un solo fichero |
| `POST /pause` · `POST /resume` | Todo |
| `POST /removals/preview` · `POST /removals` | Quitar tirando: qué se quitaría, y quitarlo (operación) |

### Destinos (`/targets`)

Se enseñan los mismos en la lista y en la foto (`ShownTargets`): uno desconectado, solo si le queda trabajo (si
vuelve, sale otra vez con sus contadores); uno oculto, solo mientras trabaja. Cada uno trae su `session`: el número de la sesión que está escrita
en el propio dispositivo, para reconocerla después o en otro equipo.

| Ruta | Qué hace |
|---|---|
| `GET /` · `POST /` | Los que hay; añadir una carpeta |
| `PATCH /{id}` | Nombre, prioridad, modo de escritura |
| `POST /{id}/pause` · `/resume` · `/cancel` · `/retry` | Pausar, seguir, cancelar, reintentar los fallidos |
| `POST /{id}/reconnect` · `/new-session` · `/refresh` | Decirle dónde está ahora; empezar de cero; mirar otra vez el disco |
| `GET /{id}/work` | Lista de trabajo entera, cada fichero con su origen (`source`); la app pinta solo las filas que se ven |
| `POST /{id}/work/first` · `/move` · `/remove` | Con los ids elegidos: copiarlos primero, cambiarlos de sitio (solo en un aislado), quitarlos (lo que espera o se copia se cancela) |
| `POST /{id}/work/forget` | Quitar lo ya copiado de la lista sin tocar el disco |
| `GET /{id}/no-room` · `POST /{id}/no-room/requeue` · `DELETE /{id}/no-room` | Lo que no cupo |

### Lectores (`/readers`) y dispositivos (`/devices`)

| Ruta | Qué hace |
|---|---|
| `POST /readers/{id}/pause` · `/resume` · `/cancel` · `/switch` | Un disco de origen |
| `PATCH /readers/{id}` | Cuántos ficheros a la vez |
| `POST /readers/{id}/helpers` · `DELETE /readers/{id}/helpers?volume=…` | Otro disco que ayuda a leer |
| `GET /devices` · `PATCH /devices?id=…` | Los que hay (también van en la foto) y, si uno no se puede usar, por qué; nombre, tipo, oculto, si deja borrar y si deja mover lo suyo (`canMove`; mover borra el original: hacen falta los dos). Se recuerda para cuando vuelva |
| `GET /devices/note?id=…` · `PUT /devices/note?id=…` | Un texto tuyo escrito en el dispositivo, junto a su marca de sesión: viaja con él y otro equipo lo lee. El motor no lo mira. Se escribe ya si se le copió algo, o con su primer fichero; hasta 32.768 caracteres. Un celular no lo guarda |
| `GET /shares` · `POST /shares` · `DELETE /shares?path=…` | Carpetas de red: cada una es un dispositivo mientras responde |

### Explorador (`/explorer`)

| Ruta | Qué hace |
|---|---|
| `GET /list?path=…` | Una carpeta, con orden y filtro; `remembered=true` da al instante lo que se recuerda |
| `GET /search` · `GET /flatten` · `POST /measure` | Buscar, ver todo junto, cuánto ocupa |
| `PUT /watched` | Qué carpetas tiene abiertas la app: las que cambian llegan por el canal (`changedFolders`). Se pide antes de leerlas |
| `POST /folders` · `POST /rename` | Crear carpeta, cambiar un nombre. En un celular ocupado espera al fichero en curso; mientras, sale marcado en la lista |
| `POST /skip` | Unas carpetas pasan a saltarse en todos los de su tipo, o vuelven |
| `POST /delete` · `/paste` · `/learn` | Operaciones |
| `POST /open` | Abrir un fichero o una carpeta en este equipo, o enseñarlo en su carpeta |
| `POST /paste/preview` | Qué choca antes de pegar |

### Herramientas (`/tools`)

Se piden, se siguen como una operación y, al acabar, lo que encontraron se pregunta con el mismo id.

| Ruta | Qué hace |
|---|---|
| `POST /rename/preview` · `POST /rename` | Cambiar muchos nombres: cómo quedarían, y hacerlo |
| `POST /compare` · `GET /compare/{id}` | Comparar dos carpetas |
| `POST /compare/{id}/preview` · `/compare/{id}/sync` | Igualarlas: qué se haría, y hacerlo |
| `POST /duplicates` · `GET /duplicates/{id}` | Ficheros repetidos |
| `POST /checksums` · `GET /checksums/{id}` · `POST /checksums/check` · `GET /checksums/check/{id}` | Sumas: calcularlas y comprobar una lista guardada |

### Operaciones (`/operations`)

`GET /`, `GET /{id}`, `DELETE /{id}` (cancelar). Borrar, pegar, quitar, renombrar en grupo, comparar… **todas se siguen igual**: mientras duran van en
la foto, y al acabar `GET /{id}` dice qué no se pudo y por qué. `DELETE` sobre una terminada la quita de la lista.

### Lo demás

| Carpeta | Rutas |
|---|---|
| `Settings` | `GET /settings`; `PATCH /settings` con lo que cambia, por grupos: `{ "memory": { "preset": "balanced" } }`. Un `null` vuelve al valor de serie, y contesta si hay que reiniciar para que valga. `GET /settings/memory-presets`: los niveles para este equipo |
| `Sessions` | `GET /sessions`: la copia sin terminar y las guardadas. `POST /unfinished/continue` · `/unfinished/save`, `DELETE /unfinished`; `POST /sessions/{nombre}/continue`, `DELETE /sessions/{nombre}`. Un dispositivo que vuelve sigue solo |
| `Favorites` | `GET` y `POST /favorites`, `PATCH` y `DELETE /favorites/{id}`; `POST /favorites/{id}/copy`: copia lo que guarda, o copia unas rutas al sitio que guarda |
| `Recent` | `GET /recent`, `DELETE /recent/{id}`: las últimas tiradas. Repetir una es pedirla otra vez con `POST /copies` |

## Buscar en todo (`/v1/index`)

Los nombres de los discos y carpetas que se elijan, siempre en memoria: también se encuentra lo que está en un disco guardado en un cajón. No hay
nada indexado hasta que se añade.

| Ruta | Qué hace |
|---|---|
| `GET /places` | Los sitios indexados: dónde, en qué disco, cuántos nombres y cómo está cada uno (`reading` la primera vez, `updating`, `ready` o `away` si no está conectado) |
| `POST /places` | Añade un disco (su raíz) o una carpeta. Contesta enseguida; se puede buscar mientras se lee |
| `DELETE /places/{id}` | Lo olvida, sin tocar el disco |
| `POST /places/{id}/refresh` | Lo lee entero otra vez. Casi nunca hace falta: se entera solo de los cambios |
| `PUT /places/{id}/table?stamp=…` · `POST /places/{id}/changes` | Para un programa con permisos de administrador: entrega los nombres de un disco NTFS, que así no se recorre ([abajo](#discos-ntfs)) |
| `GET /search?text=…` | Unas palabras en cualquier orden, sin tildes ni mayúsculas; al menos una en el nombre, las demás pueden estar en sus carpetas. Una palabra con `*` (cualquier cosa) o `?` (una letra) es el nombre entero: `*.mp4` es lo que acaba así. Con `kind`, `minLength`, `maxLength`, `place`, `order` (`best`, `name`, `length`, `modified`), `descending` y `limit`; con `inPath=true` sale también lo que solo lleva las palabras en sus carpetas. El mismo fichero en varios discos sale una vez, con sus `copies` |

### Discos NTFS

NTFS guarda todos los nombres de un disco en una tabla, y lo que cambia, en un diario. Windows solo deja leerlos a un administrador, y el servidor no lo
es: con `--ntfs-tables` espera a que otro programa se los traiga. Si en 30 segundos no empieza nadie, lee el disco por carpetas.

- Cada sitio dice en `needs` qué espera: `table`, `changes` o `nothing`; y en `stamp`, hasta dónde está al día. El `stamp` es de quien entrega: el
  servidor lo guarda y lo devuelve tal cual.
- `changes` lleva `{ "folders": ["Series\\Norte"], "stamp": "…" }`: las carpetas donde cambió algo desde el último `stamp`, desde la raíz. Se puede mandar
  también con el sitio al día, para que la próxima vez falte poco. Si el diario ya no llega tan atrás, se entrega la tabla.
- `table` va en binario, en little-endian: `XNT1`; de cada nombre, su registro (u32), el de su carpeta (u32; la raíz es el 5), sus atributos de Windows
  (u32), su tamaño (i64), su fecha en tics de UTC (i64), los bytes del nombre (u16) y el nombre en UTF-8; y al final `FFFFFFFF` y cuántos iban (u32). En
  cualquier orden: el servidor los coloca y decide cuáles entran.

## Convertir (`/v1/convert`)

Vídeo y audio con FFmpeg. El motor no guarda perfiles ni inventa nombres: cada petición trae el suyo entero y dice dónde sale cada fichero.

| Ruta | Qué hace |
|---|---|
| `GET /tools` | Si está FFmpeg, su versión y qué tarjetas comprimen de verdad en este equipo (las prueba; la primera vez tarda un momento) |
| `GET /formats` | Los formatos que salen y qué códecs admite cada uno, el de serie primero |
| `POST /files` | Lo que se puede convertir de unas rutas, mirando dentro de las carpetas; `relative` sirve para repetir su árbol en otro sitio. Como mucho, 5.000 |
| `POST /analyze` | De un fichero y un perfil: qué pistas lleva, cuáles irían, cuánto ocupará (`isExact` con una tasa fija) y, en `problem`, por qué no se puede |
| `POST /preview` | Un fotograma tal como quedará, con la marca y la letra de los subtítulos, listo para una imagen |
| `GET /jobs` · `POST /jobs` | La cola, en su orden; poner ficheros con un perfil y, en `profileName`, cómo se llama, que la cola devuelve con sus ajustes. Contesta uno a uno cuál no se admitió y por qué. Se pregunta cada segundo mientras se mira |
| `POST /jobs/pause` · `/resume` · `/cancel` · `/retry` · `/remove` · `/move` | Con los ids elegidos. `resume` los pone a esperar su turno, y siguen por donde iban; `cancel` contesta cuando no queda nada a medias; `remove` no toca lo ya convertido |
| `GET /settings` · `PUT /settings` | Cuántos van a la vez (de 1 a 8) y pararlo todo |

Un perfil es `{ "format": "mp4" }`; lo que no se dice va de serie ([valores](arquitectura.md#valores-por-defecto)). Con `format: "mp3"` sale solo el
sonido y con `"srt"`, solo los subtítulos.

Las pistas se eligen en cada fichero con `audioTracks` y `subtitleTracks`: los ids, en el orden en que van. La primera es la principal: la que suena, o
la que se ve, al abrirlo; si el perfil pega los subtítulos, se pega la primera y las demás van como pistas. Sin decirlo, las que toquen por idioma;
con una lista vacía, ninguna. Los subtítulos que no caben en el formato no se quitan callando: `SubtitleNotInFormat`.

## Las carpetas

```
Xpress.Engine.Server/
  Program.cs            arranque, puertos, cierre
  ServerApp.cs          monta los módulos, el JSON, el contrato y los errores
  Modules/
    Copy/               todo lo de copiar
      CopyModule.cs     monta lo suyo: el motor, lo que comparten sus funciones y sus errores
      Features/         Copies/  Targets/  Live/  …: un fichero por ruta; en Shell/, el pipe, que pide lo mismo que POST /copies
      Shared/           lo que usan varias de sus funciones: encontrar un destino, cómo se ve, los errores de copiar
    Index/              buscar en todo lo indexado
    Convert/            convertir vídeo y audio
  Shared/               la base, que no sabe de ningún módulo: el resultado, encontrar las rutas, el JSON, el contrato
    Errors/             los manejadores globales y los textos
```

Un fichero trae su ruta, su petición, su respuesta y su lógica: por ejemplo, `Modules/Copy/Features/Copies/StartCopy.cs`. Es un `IEndpoint`
y el servidor lo encuentra solo al arrancar: añadir una ruta es añadir su fichero. Lo previsto (no existe ese destino) se devuelve
como `Result`; ninguna ruta atrapa excepciones, y las que haya las contestan los manejadores globales de `Shared/Errors/`.

Lo vigilan pruebas (`ServerArchitectureTests`, `ContractTests`): una ruta por fichero, que contesta con `Result`, menos de 100 líneas, una función no usa otra ni un módulo a otro, cada ruta
tiene nombre y dice qué hace, y el contrato no cambia sin querer.
