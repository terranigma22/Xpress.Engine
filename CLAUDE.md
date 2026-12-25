# Xpress Engine: reglas para agentes

Solución `Xpress.Engine`: los motores de Xpress Suite, limpios y multiplataforma. El de copia (`src/Xpress.Engine.Copy`), el de convertir
(`src/Xpress.Engine.Convert`) y lo que todo cliente necesita alrededor: el explorador, el índice, el observador, los dispositivos y el servidor con la API.

Su objetivo: que cualquiera pueda crear un copiador escribiendo solo su interfaz, con la potencia de Xpress y sin cuellos de botella.
**La API de `Xpress.Engine.Server` es la única puerta**, también para quien programa en .NET.

Léelo antes de cambiar el comportamiento:

- Cómo está hecho y los valores por defecto: `docs/arquitectura.md`.
- La API: `docs/api.md`.
- Por qué es así (historia, no describe el código de hoy): `docs/historia/`.

Toda comunicación con el usuario es en español. Los nombres de código van en inglés; los comentarios, en español.

**Textos e idioma (sin excepciones):** todo texto que pueda ver un usuario (excepciones, razones, notas, errores HTTP, consola) sale de los
recursos por su clave: `Texts` + `ReasonCode` en el motor, y los suyos en cada proyecto (`DeviceTexts`, `ServerTexts`…). Nunca un literal,
tampoco en español «porque la app es en español». Cada texto nuevo va en `Strings.resx` (inglés) y `Strings.es.resx` con los mismos
marcadores. Solo lo de diagnóstico para desarrolladores (`ToString`, nombres de hilo) va en inglés fijo. Lo vigila
`tests/Xpress.Engine.Server.Tests/LocalizationTests.cs` sobre todo `src/`. Todo error de la API lleva además un código fijo (`error.code`): la
interfaz decide por él, nunca buscando palabras en `message`.

## Estructura

| Carpeta | Qué es |
|---|---|
| `src/Xpress.Engine.Copy` | El motor de copia, solo BCL: coordinador único y features en `Features/<X>/` que reaccionan a hechos; lo de cada sistema, solo en `Platforms/<Sistema>/`. En la raíz solo están la entrada (`CopyEngine`) y quien la monta (`Composition`); lo que usa la app, en `Api/`, y quien atiende lo que pide, en `Requests/` |
| `src/Xpress.Engine.Explorer` | Explorador de archivos sin interfaz, con varios paneles; copia con el motor, solo por su API. El motor no sabe que existe |
| `src/Xpress.Engine.Index` | Los nombres de discos enteros en memoria, para buscar al momento, también en los que no están conectados. No conoce ni el motor ni el explorador; los cambios se los cuenta el observador |
| `src/Xpress.Engine.Convert` | Convierte vídeo y audio con FFmpeg, en procesos aparte: qué hay en un fichero, cuánto ocupará y la cola. Solo da por hecho lo que ha comprobado. No conoce a los demás; solo la BCL |
| `src/Xpress.Engine.Observer` | Avisa de lo que cambia en unas carpetas o en un disco entero, lo haga quien lo haga. No conoce ni el motor ni el explorador; solo la BCL |
| `src/Xpress.Engine.Devices` | Qué dispositivos hay (tipo, bus, identidad), los celulares por MTP (Windows) y las carpetas de red |
| `src/Xpress.Engine.Server` | El ejecutable `xpress-engine-server`: la API HTTP. Un módulo por parte grande (`Modules/Copy/`, `Modules/Index/` y `Modules/Convert/`) y, dentro, vertical: una carpeta por función en `Features/` y un fichero por ruta, que resuelve lo suyo; ninguna función usa otra, ni un módulo a otro, y `Shared/` no sabe de ninguno (`ServerArchitectureTests`) |
| `tests/` | Un proyecto por cada uno de `src/`. En `Copy.Tests`, `Scenarios/` copia de verdad en carpetas temporales |
| `samples/Xpress.Engine.Desktop` | La app de escritorio: solo la interfaz (Tauri + React); arranca `xpress-engine-server` |
| `docs/` | Índice y glosario en `docs/README.md` |

## Principios (no negociables)

1. **El engine no sabe qué es un dispositivo.** Nada de WMI, letras de unidad, USB, teléfonos ni
   tipos de disco. Recibe rutas (o drivers) y copia. Detectar, expulsar y formatear son cosa
   de otros.
2. **El engine no decide cómo tratar un destino.** Lectura compartida o aislada, modo de
   escritura, verificación y RAM se configuran en `TargetConfig` y `EngineOptions`.
   El engine ejecuta exactamente lo configurado. No mide, no deduce y no cambia nada en silencio.
   Si una configuración es imposible, lanza un error claro al añadirla.
3. **Potente pero fácil por defecto.** Todo tiene un valor por defecto fijo, documentado y
   pensado para PCs modestos. Añadir un destino y copiar debe funcionar sin configurar nada. Al
   añadir un ajuste: siempre con valor por defecto, y se actualiza la tabla de "Valores por
   defecto" de `docs/arquitectura.md`.
4. **La seguridad manda.** Ante cualquier duda, se copia el fichero entero.
   - Se escribe en `.xpart` y se renombra solo cuando está completo y verificado.
   - Un fichero con su nombre final siempre está completo.
   - Excepción configurable: los pequeños en `SmallFileCopy.Direct` (por defecto) no se aseguran en
     el disco uno a uno, como en la suite; con `Shared`, sí. El rendimiento manda: una regla que lo
     frena se convierte en un ajuste, no se impone.
5. **Un solo lector por volumen de origen, y temporal.** El engine lo crea al llegar el primer
   fichero de ese volumen y lo quita al quedarse sin trabajo; no es un dispositivo ni se registra.
   Todas las lecturas compartidas de ese volumen pasan por su lector
   compartido. Ningún escritor compartido lee el origen por su cuenta, salvo los ficheros pequeños
   con `SmallFileCopy.Direct` (por defecto): cada disco compartido copia él mismo los suyos, como
   la suite. Los teléfonos y las memorias aisladas tienen su propio lector y escritor por diseño, y
   nunca usan la copia directa.
6. **Tamaño de trozo.** En modo compartido lo fija `EngineOptions.SharedChunk`, uno para todos los destinos.
   Solo un destino aislado tiene el suyo (`IsolatedRead`).
7. **Sin UI dentro del engine.** Ni toasts, ni sonidos, ni ViewModels, ni `Dispatcher`, ni
   estáticos globales ni service locator. El engine solo publica eventos y snapshots.
8. **SOLID es inviolable.** Cada regla tiene un solo dueño: si pide entrar en una segunda pieza, se para y se le
   busca dueño, no se copia. Un hecho se avisa de una sola forma. Lo que una pieza necesita entra por su
   constructor. Se decide antes de escribir y se repasa fichero a fichero antes de enseñarlo; que las pruebas
   pasen no basta. Lo que se pueda vigilar, a `ArchitectureTests`.
   La clase de entrada de cada proyecto (`CopyEngine`, `ConvertEngine`, `DiskIndex`) es solo una fachada: monta las piezas y les pasa lo que le
   piden. Si ahí hay que decidir algo, falta una pieza.
9. **Una feature nueva no toca todo el motor.** Lo suyo va en su carpeta, más el contrato, los textos y su línea en
   `Composition`. En otra feature solo se admite que reaccione a un aviso con su propia lógica. Si hay que meter
   en ella lógica de la nueva, el diseño está mal: se para y se consulta con el usuario antes de seguir.

10. **El motor nunca te deja tirado.** Se usa para copiar durante horas sin nadie delante: nunca se cae, nunca se bloquea,
   nunca queda a medias y se recupera de cualquier error, también de uno que nadie previó. Un error falla solo lo suyo; un disco
   colgado no afecta a los demás; toda tirada termina y dice qué no se copió y por qué. En un trabajador, atrapar solo los errores
   de disco no vale: quien pregunta siempre recibe respuesta, y lo inesperado se anota además (`NeverFallsScenarios`).

## Invariantes que nunca se rompen (los comprueban `ChaosScenarios` y `NeverFallsScenarios`)

- Nunca hay dos transferencias activas hacia el mismo fichero de destino.
- Un volumen de origen nunca tiene dos lectores vivos ni más lecturas compartidas a la vez de las que se
  pidieron: una, si no se pidió más (las copias directas de pequeños van aparte, una por destino).
- Pedir una copia o añadirle rutas nunca bloquea: encola y vuelve.
- Lectores y escritores aislados desaparecen al quedarse sin trabajo.
- Un destino pausado nunca frena a los demás.
- Todo trabajo termina, también si se cierra el engine a mitad.
- El engine nunca se queda esperando a la E/S sin plazo (`IoGuard`, `EngineOptions.StallTimeout`):
  abrir, leer, escribir, volcar, sellar, renombrar, la marca y el libre. Lo que no responde se abandona
  y el intento se reintenta solo; mejor fallar un intento que atascarse. Las esperas legítimas (RAM,
  pausa, turno) no tienen plazo. Un intento nuevo nunca escribe en el parcial de uno abandonado.
- Al terminar no queda ningún `.xpart`, la RAM vuelve a 0 y no quedan transferencias activas.
- Todo fichero con su nombre final es idéntico al origen.
- Un destino desconectado nunca gasta reintentos ni pierde su sesión; nunca se reengancha a un
  dispositivo sin certeza (marca de sesión, o identidad con todas las claves comunes iguales más
  ficheros ya completados presentes). Ante la duda, no se reengancha y se avisa.
- El engine nunca crea la raíz de un destino: si no existe, el dispositivo no está.
- Un origen movido solo se borra cuando todos sus destinos lo tienen completo y verificado y nadie
  más lo va a leer; ante la duda, se queda.
- **Los contadores de un destino dicen lo que hay en el dispositivo** (ficheros, bytes, %): lo
  entregado en la sesión que sigue allí más lo pendiente. Si algo entregado se borra (desde la app o
  desde fuera), deja de contar; si vuelve a copiarse, cuenta otra vez, pero **una ruta nunca se cobra
  dos veces en la sesión** (vuelve como recopia). Los contadores cuadran con el disco sea cual sea el
  orden en que lleguen el borrado y la copia. La velocidad media es de sesión: el tiempo en pausa o
  sin trabajo no cuenta, pero tampoco la reinicia.
- Lo de un solo sistema (P/Invoke, APIs de Windows) va solo en `Platforms/<Sistema>/`.

Cualquier cambio en el motor pasa la batería completa antes de darse por bueno: una vez (dos como mucho).

## Reglas de código

- **Coordinador:** todo el estado del motor se toca solo en él, de un mensaje en uno, así que las features no llevan candados. Una feature
  no hace E/S ni espera: pide un efecto a su trabajador y programa las esperas con `turn.After`. Lo vigila `ArchitectureTests`.
- **Trabajadores:** hacen la E/S fuera del coordinador, con plazo, y contestan siempre, pase lo que pase.
- **Piezas hoja con candado** (contadores, cadenas de escritura): nunca se cancela un token, se libera un semáforo ni se completa una tarea sin
  `RunContinuationsAsynchronously` con el candado cogido. Se decide dentro y se dispara fuera.
- **Buffers:** las referencias de un trozo (`Block`) se fijan **antes** de publicarlo, y cada destino lo suelta exactamente una vez. Cualquier
  camino de error o cancelación vacía los carriles y suelta.
- **Asincronía:** nada de `async void`, ni `.Result` / `.Wait()`, ni `Task.Run` envolviendo código que ya es asíncrono. Toda tarea lanzada se
  apunta en `BackgroundWork` y se espera al cerrar.
- **Formato:** el de `.editorconfig`, comprobado al compilar: lo que no lo cumple no compila (`if` siempre con llaves, sin `using` de sobra, todo campo privado con `_camelCase`, también las constantes).
  Lo corrige `dotnet format`.
- **Errores:** ningún `catch` vacío. Un error de un fichero se convierte en reintento o en fallo con su razón. Nunca tumba el motor ni a los
  demás destinos.
- **Identidad:** una transferencia se identifica por su `Id`, nunca por un hash de la ruta.
- **Lo que vigila el compilador:** `src/Xpress.Engine.Copy/BannedSymbols.txt` prohíbe bloquear esperando una tarea, dormir y leer la hora sin el
  `TimeProvider` del motor. Un uso legítimo va con `#pragma warning disable RS0030` y su porqué.
- **Escala:** nada en un turno del coordinador recorre toda la cola por cada fichero: con decenas de miles, congela la copia y la interfaz.
  Lo vigilan `ListScaleScenarios` y `CoordinatorGateTests`.
- **Rendimiento:** antes de declarar una mejora, se mide con un test o en la app con una copia real. No se acepta "debería ser más rápido".
- **API:** si cambia, `ContractTests` reescribe `openapi.json` y falla: se revisa el diff, se vuelve a pasar y se regeneran los tipos de la app
  (`node scripts/api-types.mjs` en `samples/Xpress.Engine.Desktop/app`).

## No se implementa sin pedirlo

- La política de deuda del destino lento.
- La reanudación de un fichero por puntos de control y la verificación por hash.
- Leer de un celular, y MTP en macOS o Linux (`docs/planes/diseno-moviles.md`).
- Los planes sin hacer de `docs/README.md`.

## Verificar antes de dar algo por terminado

```bash
dotnet build Xpress.Engine.slnx
```

```bash
dotnet test tests/Xpress.Engine.Copy.Tests
```

```bash
dotnet test tests/Xpress.Engine.Explorer.Tests && dotnet test tests/Xpress.Engine.Observer.Tests && dotnet test tests/Xpress.Engine.Index.Tests && dotnet test tests/Xpress.Engine.Convert.Tests && dotnet test tests/Xpress.Engine.Devices.Tests && dotnet test tests/Xpress.Engine.Server.Tests
```

- Los de convertir usan FFmpeg de verdad, el del sistema o el de `XPRESS_FFMPEG` (su carpeta); sin él, esos se saltan diciéndolo.
- Los tests usan carpetas temporales reales y comprueban el contenido byte a byte. Los del servidor, siempre con dispositivos falsos: el de
  verdad engancha los discos conectados.
- Todo comportamiento nuevo lleva su test: copia, cancelación, pausa, errores, valores por defecto.
- Un test que falla no se borra ni se salta para que pase.

## Commits

- Formato: `feat|fix|refactor|test|docs(scope): descripción en español` (máx. 72 caracteres),
  línea en blanco y una lista de puntos con guion.
- Scopes: `engine`, `tests`, `docs`.
- Commit o push solo cuando el usuario lo pida.
