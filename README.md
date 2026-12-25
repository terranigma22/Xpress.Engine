# Xpress Engine

**Copiar, buscar y convertir**, en Windows, macOS y Linux, con una API HTTP local.

- **Copiar** de un origen a muchos destinos a la vez, sin cuellos de botella: cada fichero se lee una sola vez y se reparte a todos.
- **Buscar** al momento en discos enteros, también en los que no están conectados.
- **Convertir** vídeo y audio con FFmpeg, con su cola.

Su objetivo es que cualquiera pueda crear un copiador escribiendo solo la interfaz, en el lenguaje que quiera.

## Ejemplo mínimo

Hace falta [.NET 11](https://dotnet.microsoft.com/download). Arranca el servidor (escucha solo en este equipo):

```bash
dotnet run --project src/Xpress.Engine.Server
```

Añade un destino y copia:

```bash
curl -X POST http://127.0.0.1:5199/v1/copy/targets \
  -H "Content-Type: application/json" -d '{"path":"/Volumes/USB"}'
# {"ok":true,"data":{"id":1}}
```

```bash
curl -X POST http://127.0.0.1:5199/v1/copy/copies \
  -H "Content-Type: application/json" -d '{"paths":["/Users/ana/Series/Show"],"targets":[1]}'
```

Y mira cómo va, en vivo:

```bash
curl -N http://127.0.0.1:5199/v1/copy/live
```

> Los discos, memorias y celulares conectados pasan solos a ser destinos: en cada uno queda una marca oculta (`.xpress-session`) para
> reconocerlo si se desconecta. No se copia nada en ellos hasta que lo pidas, y los que ocultes no se usan.

Todo contesta igual: `{ "ok": true, "data": … }` o `{ "ok": false, "error": { "code", "message" } }`. Las rutas están en
[`docs/api.md`](docs/api.md) y el contrato, en [`openapi.json`](src/Xpress.Engine.Server/openapi.json): de él se generan los tipos para
cualquier lenguaje.

```text
xpress-engine-server [--port 5199] [--data carpeta] [--parent pid] [--ffmpeg carpeta] [--pipe [nombre]] [--ntfs-tables]
```

`--parent` lo cierra cuando se cierra tu app, y `--pipe` deja [pedir copias desde la shell](docs/pipe.md). `--ntfs-tables` es para quien le
entregue los nombres de los [discos NTFS](docs/api.md#discos-ntfs) con permisos de administrador.

### Un solo ejecutable

Para repartirlo con tu app, sin que haga falta .NET en el otro equipo:

```bash
dotnet publish src/Xpress.Engine.Server -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out
```

Con `osx-arm64`, `osx-x64` o `linux-x64` sale el de los demás sistemas. Cómo usarlo desde otro proyecto, en
[`docs/api.md`](docs/api.md#usarlo-desde-otro-proyecto).

## Cómo copia

- **Una sola lectura.** Cada disco de origen se lee una vez y se reparte a todos los destinos. Las memorias y los celulares leen por su cuenta:
  uno lento no frena a los demás.
- **Un fichero con su nombre final siempre está entero.** Se escribe en un `.xpart`, se comprueba y solo entonces se renombra.
- **Desconectar es una pausa.** El destino que se va conserva lo suyo y sigue solo al volver. Si se va el origen, se le espera.
- **Un error falla solo lo suyo.** Se reintenta, y al final se dice qué no se copió y por qué. Un disco colgado no afecta a los demás.
- **No repite.** Omite lo que ya está igual en el destino.
- **«No caben».** Lo que no cabe espera en su lista, en orden, y se copia solo cuando hay sitio.
- **Memoria a medida.** Tres niveles según el equipo; lo que no se usa vuelve al sistema.
- **Pausar** se puede en general, por destino o por disco de origen, y sigue en el mismo byte.

## Buscar en todo

Indexa un disco una vez y encuentra por el nombre al momento; los cambios los sigue solo. Un disco guardado en un cajón también sale.

```bash
curl -X POST http://127.0.0.1:5199/v1/index/places \
  -H "Content-Type: application/json" -d '{"path":"/Volumes/Series"}'
```

```bash
curl "http://127.0.0.1:5199/v1/index/search?text=norte%20*.mkv&limit=20"
```

Las palabras van en cualquier orden, sin tildes ni mayúsculas, y se filtra por tipo, tamaño y sitio. El mismo fichero en varios discos sale
una vez, con todas sus copias.

## Convertir

Con FFmpeg, que no viene dentro: usa el del equipo o el de `--ffmpeg carpeta`. `GET /v1/convert/tools` dice si está y qué tarjetas
gráficas comprimen de verdad.

```bash
curl -X POST http://127.0.0.1:5199/v1/convert/jobs \
  -H "Content-Type: application/json" \
  -d '{"files":[{"source":"/Volumes/Series/Norte 1x01.mkv","output":"/Volumes/Series/Norte 1x01.mp4"}],"profile":{"format":"mp4"}}'
```

- **Antes de empezar**, qué pistas lleva, cuánto ocupará y un fotograma tal como quedará.
- **Subtítulos** pegados a la imagen o en su pista, **marca de agua**, resolución, calidad y códec.
- **La cola** se ordena, se pausa y sigue por donde iba; de 1 a 8 a la vez.
- **Solo da por hecho lo que ha comprobado**: uno a medias nunca queda con su nombre final.

## Qué más sabe hacer

- **Copiar, diferencias, espejo y sincronizar**, viendo antes qué haría cada uno.
- **Mover**: el origen se quita solo cuando todos sus destinos lo tienen.
- **Explorador** de discos y celulares: mirar, buscar, pegar, renombrar, borrar, comparar carpetas y encontrar repetidos, también mientras copia.
- **Lista de trabajo** por destino: copiar primero, quitar, reintentar.
- **Otro disco que ayuda a leer**, si tiene los mismos ficheros.
- **Sesiones** que se guardan y se retoman, e historial de cada día.
- **Una nota tuya en cada dispositivo**: un texto que viaja con él y que lee otro equipo.
- **Carpetas de red** y celulares (por MTP, en Windows) como un dispositivo más.

Los valores por defecto están pensados para equipos modestos: la tabla está en
[`docs/arquitectura.md`](docs/arquitectura.md#valores-por-defecto).

## Los proyectos

| Proyecto | Qué es |
|---|---|
| [`Xpress.Engine.Copy`](src/Xpress.Engine.Copy) | El motor de copia. Solo la BCL, sin dependencias |
| [`Xpress.Engine.Explorer`](src/Xpress.Engine.Explorer) | El explorador de archivos, sin interfaz |
| [`Xpress.Engine.Index`](src/Xpress.Engine.Index) | Buscar al momento en discos enteros, estén conectados o no |
| [`Xpress.Engine.Convert`](src/Xpress.Engine.Convert) | Convertir vídeo y audio con FFmpeg |
| [`Xpress.Engine.Observer`](src/Xpress.Engine.Observer) | Avisa de lo que cambia en un disco |
| [`Xpress.Engine.Devices`](src/Xpress.Engine.Devices) | Qué dispositivos hay, los celulares por MTP y las carpetas de red |
| [`Xpress.Engine.Server`](src/Xpress.Engine.Server) | `xpress-engine-server`: la API, la única puerta a todo lo demás |
| [`samples/Xpress.Engine.Desktop`](samples/Xpress.Engine.Desktop) | Xpress Engine Demo, la app de escritorio (Tauri + React) |

### Requisitos de la app

Es un ejemplo: se compila en el propio equipo, como cuenta [su README](samples/Xpress.Engine.Desktop/app/README.md).

| | Qué hace falta |
|---|---|
| **Todos** | **.NET 11 Runtime** y **ASP.NET Core Runtime 11**. Sin ellos la ventana abre, pero el motor no arranca |
| **Windows** | 10 u 11 de 64 bits, con WebView2 (ya viene). Los celulares por MTP solo funcionan aquí |
| **macOS** | Apple Silicon o Intel. La app no está firmada: la primera vez, clic derecho › Abrir |
| **Linux** | x64 con WebKitGTK 4.1 (Ubuntu 22.04 o posterior) |

## Compilar y probar

Hace falta .NET 11 (y Node y Rust solo para la app).

```bash
dotnet build Xpress.Engine.slnx
```

```bash
dotnet test tests/Xpress.Engine.Copy.Tests
```

Las pruebas copian de verdad en carpetas temporales y comprueban el resultado byte a byte.

## Documentación

- [`docs/README.md`](docs/README.md): índice y glosario español ↔ código.
- [`docs/arquitectura.md`](docs/arquitectura.md): cómo está hecho y por dónde empezar.
- [`docs/api.md`](docs/api.md): la API.
- [La web](https://terranigma22.github.io/Xpress.Engine/): cada motor y por qué es así, la API y la app de ejemplo, en español e inglés. Sale de `docs/site`.
- [`CLAUDE.md`](CLAUDE.md): las reglas que nunca se rompen.

## Licencia

Apache License 2.0: ver [`LICENSE`](LICENSE) y [`NOTICE`](NOTICE). Se puede usar, modificar y distribuir, también en productos cerrados y
comerciales, conservando el aviso de copyright y la licencia.
