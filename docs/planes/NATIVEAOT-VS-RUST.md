# NativeAOT frente a Rust para el motor

> Escrito para el motor de antes del corte del 23-12-2026: las rutas y los nombres de clases pueden no existir ya. Repasarlo antes de hacerlo.

> **Documento de decisión** · 8 de diciembre de 2026 · estado: **borrador, sin experimento ejecutado**
>
> Alcance: `src/Xpress.Engine.Copy` (el motor), `src/Xpress.Engine.Server` (el ejecutable),
> `src/Xpress.Engine.Host` (el puente HTTP) y su relación con la app Tauri.
>
> Pregunta que responde: **¿el motor se queda en .NET, se publica con NativeAOT o se reescribe
> en Rust?**
>
> Cómo leerlo: el resumen y la recomendación están al principio; los detalles y las evidencias,
> después. Todo lo marcado como *(a medir)* o *(a verificar)* no se ha comprobado todavía.

---

## 1. Resumen ejecutivo

El motor **se puede publicar con NativeAOT**, y es la pieza más fácil de las dos: no usa
reflexión, no tiene dependencias externas, ya usa `CreateSlimBuilder` y todo su P/Invoke está
declarado con `[LibraryImport]`. El trabajo real está en tres frentes acotados: **serialización
JSON por source generation**, **los ~80 tipos anónimos del Host** y **los textos localizados**
(ensamblados satélite).

Reescribir el motor en Rust **también es posible**, pero no es un port: es reimplementar 13.070
líneas de un motor concurrente cuyos invariantes son el producto. El coste estimado es de **9–12
meses** frente a **2–4 semanas** de NativeAOT, y el riesgo es mucho mayor.

**Recomendación:** hacer el **spike de NativeAOT** (2–4 días) antes de decidir. Si sale, da el
80–90 % del beneficio real ("quitar .NET del cliente") por una fracción del coste. Rust solo se
justifica si el objetivo es **un solo proceso** (sin sidecar ni puerto local), un binario
mínimo, o salir de .NET del todo.

**Matiz importante:** hoy el instalador ya lleva el runtime dentro (`--self-contained
-p:PublishSingleFile=true`), así que el cliente **ya no necesita instalar .NET**. NativeAOT no
añade "funciona sin .NET"; añade **instalador más pequeño, arranque casi instantáneo y menos
RAM**. Y **no elimina el sidecar**: Tauri seguiría arrancando un proceso aparte.

---

## 2. Inventario medido (estado actual)

| Pieza | Ficheros `.cs` | Líneas | Notas |
|---|---:|---:|---|
| `src/Xpress.Engine.Copy` | 109 | **13.070** | El motor. `net11.0`. **Cero paquetes NuGet**: solo BCL |
| `src/Xpress.Engine.Host` | 83 | **5.756** | Puente HTTP/pipe. **91 rutas** REST |
| `src/Xpress.Engine.Devices` | 8 | 907 | P/Invoke por sistema (Windows sobre todo) |
| `src/Xpress.Engine.Platform` | 4 | 231 | Papelera del sistema |
| `src/Xpress.Engine.Server` | 4 | 193 | `xpress-engine-server` (host fino sobre `Host`) |
| `tests/Xpress.Engine.Copy.Tests` | 42 | — | **343 casos** en 46 ficheros de test (toda la solución) |
| `samples/.../src-tauri` | 2 `.rs` | 276 | Tauri ya está en Rust; arranca el servidor .NET como sidecar |

Datos que condicionan la decisión:

- El motor **no tiene dependencias externas**: no hay ninguna librería de terceros que pueda ser
  incompatible con AOT o que haya que sustituir en Rust.
- El Host tiene **31 DTOs/records** en `Models/` y **80 apariciones de tipo anónimo** (`new { … }`,
  79 de ellas en respuestas `Results.*`). Eso es lo que más pesa en AOT.
- El servidor se publica hoy así (CI y `build-mac.sh`):
  `dotnet publish src/Xpress.Engine.Server -c Release -r <rid> --self-contained -p:PublishSingleFile=true`.
- El servidor **crea el motor en español por defecto**: `ServerCulture.Spanish`
  (`CultureInfo.GetCultureInfo("es")`) y `ServiceRegistration.cs:186` (`Culture = Spanish`). La
  localización no es cosmética: es el idioma de eventos, razones y errores de toda la app.
- El servidor ya usa `WebApplication.CreateSlimBuilder`, `InvariantGlobalization=true`,
  `PredefinedCulturesOnly=false` y `ServerGarbageCollection=false`: la configuración base es la
  que AOT recomienda.

---

## 3. Qué es NativeAOT

### 3.1. Cómo funciona

*Native AOT* (Ahead-Of-Time) compila la aplicación **entera a código máquina en el momento de
publicar**. El ejecutable resultante no contiene IL, no usa JIT y no necesita el runtime de .NET
instalado.

Pipeline de `dotnet publish` con `PublishAot=true`:

1. **Análisis y trimming.** Se recorre la app desde `Main` y se elimina todo el código que no se
   alcanza estáticamente.
2. **Análisis de compatibilidad.** Se detectan usos de reflexión, `Reflection.Emit`, serialización
   por reflexión, etc. Cada uno produce un aviso `IL2xxx`/`IL3xxx`.
3. **Generación de código nativo.** Se genera código máquina con el backend de RyuJIT, pero en
   build time.
4. **Enlace.** Se enlaza con una versión recortada del runtime (GC, thread pool, excepciones)
   usando el linker del sistema (`clang`, `link.exe`).
5. **Resultado.** Un único binario nativo para un RID concreto (`osx-arm64`, `win-x64`…).

No es "sin runtime": el GC y parte del runtime van **dentro** del binario. Lo que desaparece es
el **runtime instalable** y el **JIT**.

### 3.2. Qué no es

| Modelo | Qué lleva | ¿Necesita .NET instalado? | Arranque | Reflexión | Tamaño* |
|---|---|---|---|---|---|
| Framework-dependent | solo tu IL | Sí | normal | sí | ~2 MB |
| Self-contained | IL + runtime | No | normal | sí | ~70–100 MB |
| Self-contained single-file (**hoy**) | IL + runtime en un fichero | No | normal | sí | ~40–90 MB |
| ReadyToRun | IL + nativo parcial + runtime | No | rápido | sí | ~80–110 MB |
| **NativeAOT** | nativo + runtime mínimo | **No** | **~ms** | **limitada (source-gen)** | **~20–35 MB** |
| Rust | nativo + libc | No | ~ms | no aplica | ~5–15 MB |

\* Órdenes de magnitud para una app ASP.NET Core como esta. **Todo esto hay que medirlo** con el
binario real.

### 3.3. Qué gana y qué pierde (limitaciones oficiales)

**Gana:**

- Instalador mucho más pequeño (el runtime deja de ir dentro).
- Arranque casi instantáneo.
- Menos RAM en reposo.
- No depende de .NET en absoluto (útil si algún día se distribuye fuera de la app).
- Funciona en entornos donde no se permite JIT.

**Pierde** (lista oficial de limitaciones):

- **No hay carga dinámica de ensamblados** (`Assembly.LoadFile`): se pierden los plugins en DLL.
- **No hay `Reflection.Emit`**, ni `dynamic`, ni COM integrado en Windows.
- **Trimming obligatorio**, con sus incompatibilidades.
- **Serialización JSON por reflexión, no**: hay que usar *source generation*.
- `System.Linq.Expressions` funciona, pero interpretado (más lento).
- Genéricos con tipos valor: se generan todas las instanciaciones en build (puede engordar el
  binario).
- Diagnóstico y depuración más limitados.
- **ASP.NET Core**: Minimal APIs sí (con matices); MVC, Session y Spa **no**.

### 3.4. ASP.NET Core y AOT (lo que afecta a este proyecto)

| Feature | Soporte | ¿Se usa aquí? |
|---|---|---|
| Minimal APIs | Parcial (JSON source-gen obligatorio) | **Sí, todo el Host** |
| CORS | Sí | Sí |
| Localization | Sí | Sí (textos del motor) |
| StaticFiles / EmbeddedResource | Sí | Sí (`/docs`, página en vivo) |
| WebSockets | Sí | Sí (red entre pares / vivo) |
| MVC | **No** | No |
| Session | **No** | No |
| Spa | **No** | No |

Además: `CreateSlimBuilder` **no** trae HTTPS por defecto. El servidor abre el puerto TLS entre
pares de forma explícita (`kestrel.ListenForPeers`), así que hay que confirmar que esa ruta
funciona en AOT.

---

## 4. Auditoría: ¿se puede aplicar al motor?

### 4.1. Verde (lo que ya está bien)

- **Sin reflexión real** en `src/` con las búsquedas hechas (`Activator`, `Assembly`,
  `MakeGenericType`, `MethodInfo`, `PropertyInfo`, `Enum.Parse/GetValues/GetNames`, `dynamic`,
  `Expressions`). Solo aparece `body.GetType()` en un `JsonContent.Create` del Host, que es
  sustituible por el `JsonTypeInfo` correspondiente.
- **Sin** serializadores binarios, `BinaryFormatter`, `XmlSerializer` ni `DataContract`.
- P/Invoke con **`[LibraryImport]`** (source-generated) en el motor. Solo queda un `[DllImport]`
  en `Platform/RecycleBins/WindowsRecycleBin.cs` (compatible, pero el analizador avisa).
- **`CreateSlimBuilder`** ya está en `Server/Program.cs` y en `LiveServer`.
- `InvariantGlobalization=true` ya puesto (quita ICU y reduce tamaño).
- Canales, `Lock`, `SafeFileHandle`, `RandomAccess`, `FileSystemWatcher`, `DriveInfo`,
  `GC.GetGCMemoryInfo`, `NamedPipeServerStream`: todos soportados por AOT.
- **Cero dependencias NuGet** en el motor: nada de terceros que bloquee.

### 4.2. Amarillo (trabajo mecánico, sin riesgo de diseño)

**JSON (18 usos en 9 ficheros):**

| Fichero | Qué serializa |
|---|---|
| `Copy/Journal/Journal.cs` | Diario de sesión (`JsonStringEnumConverter`) |
| `Copy/History/History.cs` | Historial del día (`JsonStringEnumConverter`) |
| `Copy/History/FileHistorySink.cs` | Lectura del historial |
| `Copy/Jobs/CopyPipe.cs` | Peticiones del pipe |
| `Host/Services/Settings/Settings.cs` | Ajustes |
| `Host/Services/Network/PeerStore.cs` | Equipos emparejados |
| `Host/Services/Network/PeerIdentity.cs` | Identidad |
| `Host/Services/Network/PeerDiscovery.cs` | Descubrimiento |
| `Host/Services/Network/RemoteTargetDriver.cs` | Peticiones al agente remoto |

Qué hay que hacer:

- Añadir un `JsonSerializerContext` por ensamblado (motor y Host) con `[JsonSerializable]` para
  cada tipo.
- Registrar el contexto en `ConfigureHttpJsonOptions`:
  `options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default)`.
- Cambiar `JsonStringEnumConverter` por `JsonStringEnumConverter<T>` o activar
  `JsonSourceGenerationOptions(UseStringEnumConverter = true)`.

**Host: 31 DTOs + ~80 tipos anónimos.**

- Los anónimos (`Results.Ok(new { error = … })`) **no se pueden meter en un contexto source-gen**.
  Hay que darles nombre (records pequeños) o serializarlos con su `JsonTypeInfo`. Es el grueso del
  trabajo del Host: mecánico, pero toca muchas líneas.
- Efecto secundario positivo: nombrar esos tipos mejora el contrato y la documentación de la API.

**TLS/PFX entre pares:** `PeerIdentity` crea y carga certificados (`CertificateRequest`,
`X509CertificateLoader.LoadPkcs12FromFile`) y `SslStream` valida la huella. Debe probarse en el
binario AOT de cada sistema.

**Pipe:** `NamedPipeServerStream` es compatible, pero conviene un test específico en el binario
publicado (Windows y Unix).

**CI:** `TreatWarningsAsErrors=true` hace que **cualquier aviso AOT/trim sea error**. Para el spike
se desactiva temporalmente (`-p:TreatWarningsAsErrors=false`); para producción se corrigen todos.

### 4.3. Rojo / a verificar

1. **Localización (el riesgo principal).**
   `Texts.cs` usa `ResourceManager` con `Strings.resx` (neutro, inglés) y `Strings.es.resx`, que se
   compila a un **ensamblado satélite** (`es/Xpress.Engine.Copy.resources.dll`). AOT no tiene
   cargador de ensamblados. Hay que verificar si `ResourceManager.GetString(key, "es")` encuentra
   el satélite en el binario AOT.
   - Si **no** lo encuentra, el motor **cae al inglés en silencio** (no lanza): la app entera
     hablaría inglés. Los `LocalizationTests` actuales corren en JIT y **no lo detectarían**.
   - **Arreglo acotado si falla:** generar un diccionario desde los `.resx` en build (o embeber
     los dos idiomas en el ensamblado principal) y que `Texts` lea de ahí. Es un fichero
     (`Resources/Texts.cs`) más un generador; 1–2 días.
2. **Validación real del binario.**
   Los 343 tests corren en JIT. `HostTests` monta la app **en proceso** (`CreateSlimBuilder` +
   `StartAsync`), así que **no** prueban el binario AOT. Hace falta un *smoke test* que arranque
   el ejecutable publicado y pegue a `/api/…`, **incluido el idioma español**.
3. **Cross-compilación.**
   - Cross-*SO* **no** está soportado: hay que publicar en cada sistema (el CI ya compila en
     Windows, macOS y Linux).
   - Cross-*arquitectura* **sí**: macOS trae los toolchains x64 y arm64 en Xcode, así que el
     `osx-x64` compilado en un runner Apple Silicon sigue siendo viable.
   - Linux necesita `clang` y `zlib1g-dev`; Windows, las C++ build tools (los runners de GitHub ya
     las traen); macOS, Xcode.

### 4.4. El coste real está en el Host, no en el motor

El motor es prácticamente AOT-ready. El Host es el que aporta la deuda:

- ~80 tipos anónimos que nombrar.
- 31 DTOs que registrar en el contexto JSON.
- TLS entre pares, pipe y documentación incrustada que probar.
- Red y página en vivo, que pueden quedarse fuera del primer spike.

**Estrategia recomendada:** separar el spike del motor del spike del Host. Un host mínimo AOT
(solo `/api/copy`, `/api/snapshot`, `/api/events`) demuestra si **el motor** funciona en AOT sin
arrastrar la deuda del Host.

---

## 5. El matiz que decide: AOT no quita el sidecar

Hoy:

```
Tauri (Rust) ──arranca──▶ xpress-engine-server (proceso .NET) ──HTTP 127.0.0.1:5199──▶ UI
```

Con NativeAOT:

```
Tauri (Rust) ──arranca──▶ xpress-engine-server (binario NATIVO) ──HTTP 127.0.0.1:5199──▶ UI
```

Sigue habiendo **proceso aparte, puerto local y pipe**. Lo que desaparece es **.NET**, no el
sidecar.

Con Rust embebido en Tauri:

```
Tauri (Rust + motor en proceso) ──▶ UI
```

Desaparecen proceso, puerto y pipe. Es la única opción que da **un solo proceso**.

Esta diferencia es la que hay que decidir: si el objetivo es "que el instalador no lleve .NET",
AOT basta. Si el objetivo es "que no haya un segundo proceso", hace falta Rust.

---

## 6. La opción Rust, en corto

### 6.1. Qué implicaría

No es traducir archivo por archivo: es **reimplementar** el motor. Los 13.070 líneas no son el
valor; el valor son los invariantes de `CLAUDE.md` y los 343 tests que los vigilan.

Lo que hay que reconstruir:

- Lectura compartida con reparto por referencia (`Block` + contador + pool).
- Lectura aislada por destino.
- Colas por origen (`TransferQueue`) y orden de prioridad.
- Presupuesto de RAM, pool de bloques y reserva de RAM libre.
- Escritura segura (`.xpart` → verificar → renombrar), volcado y fsync por sistema.
- Pausa, cancelación real, reintentos, «No caben».
- Reconexión, marca de sesión, identidad de dispositivo.
- Contadores que cuadran con el disco.
- Diario, historial, explorador e índice, mover, sync/differences/mirror, telemetría.

### 6.2. Equivalencias (nada es "solo .NET")

| Hoy (.NET) | Rust |
|---|---|
| `System.Threading.Lock` | `parking_lot::Mutex` |
| `Channel<T>` | `tokio::sync::mpsc` / `crossbeam` |
| `TaskCompletionSource` + `RunContinuationsAsynchronously` | `oneshot` / `Notify` |
| `CancellationTokenSource` | `tokio_util::CancellationToken` |
| `SemaphoreSlim`, `Interlocked`, `Volatile` | `Semaphore`, `Atomic*` |
| `Block` + `SetReferences`/`Release` | **`Arc<Block>` + `Drop`** (mejor que el original) |
| `RandomAccess.ReadAsync` | `pread`/`read_at` (`seek_read` en Windows) |
| `FileStream` + `FileShare` | `OpenOptions` + `share_mode` |
| `FileSystemWatcher` | crate `notify` |
| `DriveInfo`, `GC.GetGCMemoryInfo` | `sysinfo`, `statvfs`, `GetDiskFreeSpaceExW` |
| `LibraryImport` (mach, kernel32, libc) | `libc`, `mach2`, `windows-sys` |
| `resx` + `CultureInfo` | `fluent` / `rust-i18n` |
| `System.Text.Json` | `serde` |
| Kestrel / ASP.NET | `axum` + `tower` |
| X509 + pinning + QR | `rustls` + `rcgen` |

### 6.3. Lo que Rust hace mejor

- `Arc` + `Drop` **elimina** la clase de bug de `Block` (referencias mal puestas o doble
  liberación).
- Sin GC: la RAM vuelve a 0 de verdad, sin el `GC.Collect` agresivo de `BlockPool`.
- Binario de ~5–15 MB.
- Un solo proceso si se embebe en Tauri (sin puerto, sin pipe, sin aviso de firewall).
- Cross-compiling y CI más simples.

### 6.4. Lo que Rust complica

- **Tokio no tiene E/S de fichero asíncrona real** (`tokio::fs` es `spawn_blocking`). El motor ya
  es "un lazo por destino", así que `std::fs` + hilos + `pread/pwrite` es probablemente más
  simple e igual de rápido. No hay que arrastrar `async` a todas partes.
- Las garantías de durabilidad son tuyas: hay que portar la secuencia exacta (`write` → `fsync` →
  `rename` → `fsync` del directorio) y probarla con apagones simulados.
- **La API de extensibilidad .NET desaparece**: `ITargetDriver`, `IJournalStore`, `IHistorySink`…
  pasan a traits de Rust (solo clientes Rust) o a un protocolo. Si algún tercero escribe drivers
  en .NET, es una ruptura.
- Los 343 tests son xunit/C#: hay que portarlos o montar una suite de conformidad contra la API.
- Windows es el mercado principal y hoy está menos validado que macOS; la reescritura añade una
  variable nueva.

### 6.5. Estimación

| Entregable | Tiempo |
|---|---|
| Spike con copia real (planificador + lector compartido + aislado + `.xpart` + snapshot) | 2–4 semanas |
| MVP con paridad de copia (E1–E3b, sin red ni vivo) | 2–3 meses |
| Motor completo con estrés verde varias veces | 6–9 meses |
| Motor + Host + app | **9–12 meses** |

El último 20 % (invariantes bajo concurrencia, Windows, rendimiento) es la mitad del tiempo.

---

## 7. Comparación

| | Hoy (JIT, self-contained) | NativeAOT | Rust |
|---|---|---|---|
| Código que se toca | nada | publish + JSON + textos | **todo** |
| Tiempo | 0 | **2–4 semanas** (motor: días) | 9–12 meses |
| ¿Necesita .NET el cliente? | No | No | No |
| Tamaño del servidor* | ~40–90 MB | ~20–35 MB | ~5–15 MB |
| Arranque* | normal | ~ms | ~ms |
| ¿Quita el sidecar? | No | **No** | **Sí** (si se embebe) |
| Plugins .NET de terceros | Sí | **No** | No |
| API de extensión actual | Se mantiene | Se mantiene | **Se pierde** |
| Riesgo | — | Bajo/acotado | Alto |
| Rendimiento de copia | Base | Igual (I/O-bound) | Igual (I/O-bound) |

\* A medir con el binario real.

**Sobre rendimiento:** no es un argumento para ninguna de las dos. Las cifras actuales
(`docs/rendimiento.md`: 3.000 ficheros en 1,23 s, 10.000 en 5,5 s) ya son I/O-bound; ni AOT ni Rust
mueven el disco más rápido.

---

## 8. Matriz de decisión

| Si el objetivo real es… | La opción es… |
|---|---|
| Que el cliente no tenga .NET | **Ya se cumple** (self-contained) |
| Instalador más pequeño y arranque rápido | **NativeAOT** |
| Un solo proceso, sin sidecar ni puerto | **Rust** (embebido en Tauri) |
| Mantener `ITargetDriver` y la API .NET | **NativeAOT** (o quedarse) |
| Más velocidad de copia | **Ninguna**: el límite es el dispositivo |
| Salir de .NET del todo | **Rust** |
| Presupuesto de semanas | **NativeAOT** |
| Presupuesto de meses y apuesta estratégica | **Rust** |

---

## 9. Experimento propuesto (spike)

Objetivo: saber en **2–4 días** si AOT es viable, sin tocar el comportamiento.

### Día 1 — Analizadores y primera publicación

1. Activar analizadores en el motor (sin publicar):

   ```xml
   <!-- src/Xpress.Engine.Copy/Xpress.Engine.Copy.csproj -->
   <IsAotCompatible>true</IsAotCompatible>
   ```

   ```bash
   dotnet build Xpress.Engine.slnx
   ```

   `IsAotCompatible` activa `IsTrimmable`, `EnableTrimAnalyzer`, `EnableSingleFileAnalyzer` y
   `EnableAotAnalyzer`. Los avisos que salgan ya dicen dónde está el trabajo.

2. Publicar AOT (sin romper el build por warnings durante el spike):

   ```bash
   dotnet publish src/Xpress.Engine.Server -c Release -r osx-arm64 \
     -p:PublishAot=true -p:TreatWarningsAsErrors=false
   ```

   En Linux: `sudo apt-get install -y clang zlib1g-dev`. En Windows: carga de trabajo C++ de
   Visual Studio. En macOS: Xcode.

3. Recoger: número y tipo de avisos, tamaño del binario y tiempo de arranque.

### Día 2 — Host mínimo AOT (aísla el motor del Host)

Crear un host de prueba (fuera de `src/`, por ejemplo en `samples/`) que:

- Use `CreateSlimBuilder` y un `JsonSerializerContext`.
- Exponga solo `/api/copy`, `/api/snapshot` y `/api/events`.
- Arranque el motor con `Culture = "es"`.

Así se comprueba el motor (lectores, escritores, memoria, JSON del diario) sin la deuda de los 80
tipos anónimos ni la red entre pares.

### Día 3–4 — Medición y criterios de parada

| Medición | Cómo | Criterio |
|---|---|---|
| Copia correcta | 3.000 y 10.000 ficheros pequeños a 2 compartidos + 1 aislado; comparar byte a byte | Idéntico al actual |
| Contadores | Snapshot al terminar | Cuadran con el disco |
| Estrés | 3 pasadas seguidas de la batería | Sin cuelgues ni `.xpart` |
| Español | Eventos y razones con `Culture = es` | Textos en español (no fallback a inglés) |
| Tamaño | `ls -lh` del binario | < 40 MB (a medir) |
| Arranque | tiempo hasta el primer 200 en `/api/snapshot` | < 100 ms (a medir) |
| Throughput | misma copia que el .NET actual | ±10 % |
| RAM | RSS en reposo y en copia | ≤ actual |

**Criterio de parada:** si falla la copia byte a byte, los contadores, el estrés o el español, se
para y se decide con datos. Si el único fallo es el satélite de textos, se aplica el generador de
`Texts` y se repite (1–2 días).

---

## 10. Plan según el resultado

**Si AOT sale:**

1. Nombrar los ~80 tipos anónimos del Host (mejora el contrato de paso).
2. Contextos JSON del motor y del Host.
3. Resolver la localización (si hizo falta).
4. Corregir los avisos AOT con `TreatWarningsAsErrors=true`.
5. Smoke test del binario AOT en el CI de los tres sistemas.
6. Cambiar el publish del CI y de `build-mac.sh` a AOT; dejar el publish JIT un release como
   respaldo.
7. Medir tamaño del instalador final y arranque en la app.

**Si AOT no sale:**

- Quedarse en JIT self-contained (ya funciona) y no gastar más.
- Rust solo si aparece un requisito nuevo que lo justifique (un proceso, tamaño, salir de .NET).

---

## 11. Riesgos y mitigaciones

| Riesgo | Probabilidad | Impacto | Mitigación |
|---|---|---|---|
| Los satélites de textos no cargan en AOT | Media | Alto (todo en inglés) | Probar en el día 1; generador de `Texts` si falla |
| Los ~80 anónimos del Host son más trabajo del previsto | Alta | Medio | Nombrarlos por áreas; el motor no depende de ello |
| TLS/PFX entre pares falla en AOT | Baja/Media | Medio | Dejar la red fuera del primer spike; probar aparte |
| Avisos AOT con `TreatWarningsAsErrors` | Alta | Bajo | Desactivar en el spike; corregir antes de producción |
| El binario AOT no está cubierto por los tests | Alta | Alto | Smoke test que arranca el ejecutable publicado |
| Linux/Windows necesitan toolchain nativo en CI | Media | Bajo | Instalar `clang`/C++ en los runners |
| Rust: romper invariantes y perder datos | Media | **Muy alto** | No hacerlo sin suite de conformidad y oráculo .NET |
| Rust: 9–12 meses sin entregar | Alta | Alto | No empezar sin spike y criterio de parada |

---

## 12. Preguntas abiertas (para decidir)

1. **¿Cuál es el objetivo real?** ¿Instalador más pequeño, un solo proceso, salir de .NET, o
   simplemente explorar?
2. **¿Aceptas que AOT no quite el sidecar?** Si la respuesta es "no", el debate es Rust.
3. **¿Hay terceros usando `ITargetDriver` u otras interfaces .NET?** Si los hay, AOT es la única
   opción que no rompe la API.
4. **¿Windows entra en el alcance desde el día 1?** Cambia el esfuerzo de validación.
5. **¿Cuánto presupuesto hay?** Semanas → AOT. Meses → se puede hablar de Rust.
6. **¿Qué se hace si el satélite falla?** ¿Se acepta el generador de textos o se descarta AOT?

---

## 13. Recomendación

1. **Hacer el spike de NativeAOT ya** (2–4 días), empezando por el motor y un host mínimo.
2. **No empezar Rust** hasta tener el resultado del spike y una respuesta clara a la pregunta 1.
3. Si AOT sale: adoptarlo. Es el 80–90 % del beneficio por el 5 % del coste.
4. Si AOT no sale: quedarse en JIT y replantear solo si aparece un requisito que Rust resuelva y
   AOT no (un proceso, tamaño, salir de .NET).
5. Si algún día se decide Rust: hacerlo como *strangler* (motor Rust detrás del mismo contrato
   REST, .NET como oráculo, área por área), nunca como traducción línea a línea.

---

## Anexo A: evidencias

Comandos usados para el inventario y la auditoría (8 de diciembre de 2026):

```bash
# Tamaño por proyecto
for d in src/*; do
  printf '%s\t%s\n' "$(find "$d" -name '*.cs' -not -path '*/obj/*' -not -path '*/bin/*' \
    -exec cat {} + | wc -l)" "$d"
done

# Tests
grep -rn "\[Fact\]\|\[Theory\]" tests --include="*.cs" | wc -l          # 343

# Rutas REST
grep -rho 'Map\(Get\|Post\|Put\|Delete\)("[^"]*"' src/Xpress.Engine.Host \
  --include="*.cs" | wc -l                                              # 91

# Tipos anónimos en el Host
grep -rn "new {" src/Xpress.Engine.Host --include="*.cs" | wc -l        # 80

# Usos de JsonSerializer
grep -rn "JsonSerializer\.\(Serialize\|Deserialize\)" src --include="*.cs" \
  | grep -v obj | wc -l                                                 # 18

# Reflexión (sin resultados en src, salvo body.GetType() en un JsonContent)
grep -rn "\.GetType()\|Type\.GetType\|GetProperties(\|GetMethods(\|GetCustomAttribute\|CreateInstance" \
  src --include="*.cs" | grep -v obj

# Publicación actual
grep -n "dotnet publish" .github/workflows/build.yml samples/Xpress.Engine.Desktop/build-mac.sh
```

Datos clave citados en el documento:

- `src/Xpress.Engine.Copy`: 109 ficheros, 13.070 líneas, sin `PackageReference`.
- `src/Xpress.Engine.Host`: 83 ficheros, 5.756 líneas, 91 rutas, 31 DTOs, 80 anónimos.
- `src/Xpress.Engine.Server`: `CreateSlimBuilder`, `InvariantGlobalization=true`,
  `PredefinedCulturesOnly=false`, `ServerGarbageCollection=false`.
- `src/Xpress.Engine.Copy/Resources/Texts.cs:21`: `ResourceManager` sobre
  `Strings.resx`/`Strings.es.resx` (satélite).
- `src/Xpress.Engine.Host/Hosting/ServiceRegistration.cs:186`: `Culture = ServerCulture.Spanish`.
- `src/Xpress.Engine.Host/Hosting/ServiceRegistration.cs:98`: `ConfigureHttpJsonOptions` (aquí va
  el `TypeInfoResolverChain`).
- CI: `dotnet publish … --self-contained -p:PublishSingleFile=true` (por RID).

## Anexo B: referencias oficiales (consultadas el 2026-12-08)

- Native AOT deployment overview: <https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/>
  (incluye la lista de limitaciones y las arquitecturas soportadas).
- ASP.NET Core support for Native AOT: <https://learn.microsoft.com/en-us/aspnet/core/fundamentals/native-aot>
  (tabla de features, `CreateSlimBuilder`, JSON source-gen).
- Cross-compilation: <https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/cross-compile>
  (cross-OS no; cross-arquitectura sí; Xcode trae ambos toolchains en macOS).
- AOT warnings: <https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/fixing-warnings>
- Trimming incompatibilities: <https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/incompatibilities>

Documentos internos relevantes:

- `CLAUDE.md`: principios, invariantes y reglas de concurrencia.
- `docs/arquitectura.md`: piezas del motor y orden de candados.
- `docs/rendimiento.md`: cifras medidas y por qué el motor es como es.
- `docs/diseno-engine.html`: diseño completo, valores por defecto y fases.
