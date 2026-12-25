# Diseño: agente remoto

> Escrito para el motor de antes del corte del 23-12-2026: las rutas y los nombres de clases pueden no existir ya. Repasarlo antes de hacerlo.

**Estado:** borrador para revisar (2026-12-07). Solo diseño: no se implementa nada sin aprobarlo, y
la parte de copia por socket necesita drivers de destino, que CLAUDE.md deja para una fase posterior.

## Qué es

La **app completa** (UI más `xpress-engine-server`) está instalada en varios PC de la red, y las apps
se comunican entre ellas. Cada servidor tiene además un **modo agente**: la parte que atiende a las
otras apps. No hay un PC «central» ni un servidor especial: todas las apps son **iguales** (pares) y
cualquiera puede copiar a los discos de cualquier otra con la que esté emparejada. También vale un
servidor solo, sin ventana, en un PC que no se usa (un NAS casero o un PC de la tienda).

En este documento, «la app» es la que copia y «el agente» es la otra app vista desde ella. Un mismo
PC es las dos cosas a la vez.

Cuando la app de este PC encuentra a otra, se empareja con ella y, a partir de ahí:

1. ve los **dispositivos reales** de ese PC (tipo, bus, identidad, espacio), no solo una carpeta
   compartida;
2. puede **copiar a ellos por un socket propio**, sin depender de que alguien haya compartido la
   carpeta por SMB o NFS;
3. recibe sus **avisos** (dispositivo conectado o quitado, disco casi lleno, agente que se apaga) y
   su **«Hoy»**.

Hoy la red ya funciona de otra manera, y debe seguir funcionando:

- `NetworkShareProvider` da como dispositivos `Network` las carpetas que el usuario registra a mano
  (`\\servidor\recurso` o un recurso montado), con identidad `share` = la ruta normalizada.
- Para el engine son una carpeta más: un error de red cuenta como desconexión y, si el destino no
  admite escribir sin búfer, el cliente lo configura «con búfer».

El agente no sustituye esto: lo completa. SMB sigue siendo la vía sin instalar nada en el otro PC.

## Qué no cambia

Los principios de CLAUDE.md siguen intactos. Así encaja cada uno:

| Principio | Cómo se respeta |
|---|---|
| El engine no sabe qué es un dispositivo | Los dispositivos remotos los da un `IDeviceProvider` del cliente. El engine solo ve un destino con un driver. |
| El engine no decide cómo tratar un destino | El perfil «red» del cliente elige `Read`, `WriteMode` y `Verify`. Si el driver remoto no admite algo (por ejemplo `Unbuffered`), `AddTarget` falla con un error claro. Nada se cambia en silencio. |
| Fácil por defecto | El agente está apagado por defecto. Al encenderlo, todo tiene valor por defecto (puerto, tiempos, perfil). |
| La seguridad manda | El agente escribe en `.xpart` y solo renombra cuando la app le confirma que el fichero está completo y verificado. |
| Un solo lector por volumen de origen | El origen se lee en este PC, con su lector de siempre. Al agente solo le llegan bloques ya leídos. |
| Tamaño de trozo | El bloque sigue siendo el de `SharedChunk` (o el del aislado). El socket puede trocearlo en tramas, pero el bloque del pool no cambia. |
| Sin UI dentro del engine | Los avisos del agente son eventos del cliente (Host). El engine no sabe que existen. |

## 1. Descubrimiento y emparejamiento

### Encender el agente

Cada app lo enciende en sus ajustes («Permitir que otros equipos de la red vean mis discos y copien
en ellos»). La app de escritorio arranca entonces su servidor con `--agent`. Un servidor sin ventana
se arranca igual, con `xpress-engine-server --agent`.

- **Ver a los demás no necesita el agente encendido.** Una app con el agente apagado puede buscar
  otras apps, emparejarse y copiar a ellas; solo no ofrece sus propios discos.
- **El emparejamiento es mutuo.** Con un solo código, cada app queda emparejada con la otra en los dos
  sentidos (cada una fija el certificado de la otra y recibe un token de la otra). Así A puede copiar
  a B y B a A, si las dos tienen el agente encendido.

- **Apagado por defecto.** Sin `--agent`, el servidor solo escucha en `127.0.0.1`, como hoy.
- El agente abre **otro puerto**, por defecto `5200`, **solo con TLS**. Nunca expone el puerto local
  `5199` ni su API completa a la red.
- Por el puerto del agente solo existe la superficie `/agent/*` (ver «Superficie del agente»). No
  hay `/api/copy`, ni ajustes, ni explorador libre.

### Anuncio por mDNS / DNS-SD

- El agente anuncia el servicio `_xpress-agent._tcp.local` con su puerto.
- El TXT lleva solo lo necesario para listarlo, nada secreto:
  - `id`: huella corta del certificado del agente (identidad estable del equipo);
  - `name`: nombre del equipo que elige el usuario remoto;
  - `proto`: versiones de protocolo que habla (`1-1`);
  - `ver`: versión del servidor.
- La app de este PC escucha el servicio y enseña «Equipos en la red», marcando los ya emparejados.
- **Alta a mano** por `IP:puerto` para cuando mDNS no llega: otra subred, VLAN, Wi-Fi de invitados
  o un firewall que bloquea el UDP 5353.
- mDNS no está en la BCL. Va en el paquete del agente, no en el núcleo, con una implementación
  mínima sobre `UdpClient` o una librería pequeña.

### Emparejamiento con código

Objetivo: que nadie de la red pueda hacerse pasar por el agente ni por la app, sin depender de una
autoridad de certificados.

1. El agente genera **una sola vez** un certificado autofirmado (su identidad). La app hace lo mismo.
2. El usuario remoto pulsa «Emparejar un equipo». El agente enseña un **código de un solo uso**:
   8 caracteres en base32 (unos 40 bits), por ejemplo `K7QF-2M9X`. Caduca a los 5 minutos y admite
   como mucho 5 intentos fallidos.
3. En este PC el usuario elige el equipo y teclea el código. La app abre TLS con el agente sin
   validar aún su certificado.
4. **El código se ata al canal TLS.** La app manda `HMAC(código, huella del certificado del agente
   tal como la vio)` y su propio certificado. El agente lo comprueba con la huella de su
   certificado real. Si hay alguien en medio presentando otro certificado, las huellas no coinciden
   y falla. El agente responde con `HMAC(código, huella del certificado de la app)`, y la app lo
   comprueba igual. En .NET la huella del canal sale de
   `TransportContext.GetChannelBinding(ChannelBindingKind.Endpoint)`, sin dependencias.
5. Si los dos lados cuadran, cada uno **fija** la huella del otro y el agente entrega un **token**
   de 256 bits para ese emparejamiento.
6. Los dos equipos enseñan el nombre del otro y la huella corta para que el usuario lo vea.

Después del emparejamiento:

- Toda conexión es **TLS 1.3 con el certificado fijado**. Un certificado distinto corta la conexión
  y avisa: el agente cambió o alguien se hace pasar por él. Nunca se acepta en silencio.
- Cada petición lleva `Authorization: Bearer <token>`. El token se guarda en el almacén del sistema:
  DPAPI en Windows, Llavero en macOS, libsecret en Linux. Nunca en el JSON de ajustes.
- El usuario remoto ve la lista de equipos emparejados y puede **revocar** uno. Su token deja de
  valer al momento y sus conexiones se cierran.

Alternativa más fuerte para una fase posterior: un PAKE (SPAKE2 o CPace) en lugar de HMAC con
código. Evita que un atacante que capture el intercambio pruebe códigos sin conexión. Hoy no está
en la BCL; con un código de 40 bits que caduca en 5 minutos y está atado al canal, el riesgo es
bajo. Queda como pregunta abierta.

### Superficie del agente

Todo bajo TLS fijado y con token, y solo para los dispositivos que el usuario remoto haya marcado
como «compartidos con equipos emparejados»:

| Ruta | Qué hace |
|---|---|
| `POST /agent/pair` | Emparejar con código. Es la única ruta sin token. Tiene límite de intentos. |
| `GET /agent/hello` | Versión, protocolos, capacidades (`hash`, `explorer`, `checkpoint`…) y nombre del equipo. |
| `GET /agent/devices` | Los dispositivos compartidos, con el mismo `DeviceInfo` que `/api/devices`. |
| `GET /agent/events` | Avisos en vivo (ver sección 4), por WebSocket o Server-Sent Events. |
| `GET /agent/today` | El «Hoy» del equipo remoto. |
| `/agent/data` | El canal de datos de la copia (sección 3, fase posterior). |

## 2. Dispositivos remotos: `RemoteDeviceProvider`

Un `IDeviceProvider` más, que se suma a los del sistema con `DeviceProvider.Combine`, igual que
`NetworkShareProvider`.

- Pide `/agent/devices` a cada agente emparejado. Mejor aún, se suscribe a `/agent/events` y usa la
  lista que llega por ahí en lugar de sondear.
- `List()` **nunca espera a la red**: devuelve la última lista conocida de cada agente, como hace
  hoy `NetworkShareProvider` con sus sondas. Un agente que no responde en su plazo (por defecto 5 s)
  desaparece de la lista: para quien lo use como destino, está desconectado.
- Cada dispositivo remoto conserva **su tipo, bus, sistema de ficheros, espacio y modelo reales**:
  una memoria USB del otro PC llega como `Memory` y `Usb`, no como `Network`. Así el cliente le aplica
  su perfil de siempre (aislado si es memoria) y la UI la pinta como lo que es, con el nombre del
  equipo al lado.
- **Id:** `agent:<idAgente>/<Id remoto>`, para que nunca choque con un dispositivo local.
- **Root:** un URI opaco, `xpress://<idAgente>/<Id remoto>/`. No es una ruta del sistema de
  ficheros y solo la entiende el driver remoto (sección 3).
- **Identidad:** las claves que da el agente (`VolumeSerial`, `SerialNumber`, `DeviceId`…) más
  `agent = <idAgente>`. Ver «Identidad y reenganche».

### Identidad y reenganche

Las reglas de reenganche del engine no cambian: todas las claves comunes iguales, al menos una en
común, y ficheros ya completados presentes, o la marca de sesión. Lo que cambia es qué claves
llegan:

| Vía | Claves | Consecuencia |
|---|---|---|
| Carpeta SMB registrada a mano | `share` (ruta normalizada) | Como hoy. Solo se reconoce a sí misma. |
| Dispositivo por agente | `agent` + claves reales del disco remoto | Se reconoce aunque el agente cambie de IP o el disco cambie de letra en el otro PC. |
| El mismo disco, enchufado luego en este PC | Claves reales sin `agent` | Las comunes (`VolumeSerial`…) coinciden. Con la marca de sesión o con ficheros completados presentes, se reengancha en local: es el mismo disco físico. |

- `share` y las claves del agente **nunca tienen claves en común**. Por eso una carpeta SMB y un
  dispositivo del agente nunca se confunden entre sí. Es lo seguro: ante la duda, no se reengancha.
- **Riesgo: el mismo disco por dos vías.** Si el usuario tiene registrada `\\pc2\Pelis` y además el
  agente de `pc2` ofrece el disco que la contiene, serían dos destinos distintos sobre los mismos
  ficheros. Eso puede romper «nunca dos transferencias hacia el mismo fichero». Para evitarlo:
  - el agente informa en cada `DeviceInfo` de los recursos SMB que publica de ese volumen;
  - `DeviceAttacher` no engancha una carpeta SMB que el agente ya ofrece, y la UI enseña una sola
    entrada («por agente») con una nota.
- La marca de sesión `.xpress-session` la escribe y la borra el agente en la raíz del disco remoto,
  a petición del engine a través del driver. Funciona igual que en local.

### Auto-enganche

Por defecto, los dispositivos remotos **no se enganchan solos**: el usuario los activa a mano la
primera vez. El otro PC puede estar usando ese disco con su propia app, y copiar ahí sin que nadie lo
pida es peor que no copiar. Después, la política de enganche de cada dispositivo es la de siempre.

## 3. Copia por socket

### Tres caminos

| Opción | Cómo | A favor | En contra |
|---|---|---|---|
| **A. Seguir con SMB** | El agente solo informa; la copia va por la carpeta compartida. | Cero cambios en el engine. Ya funciona. | Hay que compartir y montar a mano. Credenciales del sistema. Sin control del disco remoto (nunca crea la raíz, pero no distingue una memoria de un disco). La desconexión SMB puede colgar segundos o minutos. |
| **B. Driver de destino remoto** | El engine de este PC sigue mandando: lee, reparte y decide. El agente solo escribe con primitivas seguras (abrir `.xpart`, escribir, volcar, verificar, renombrar). | Una sola fuente de verdad: la cola, los contadores, la pausa, las prioridades y el reenganche son los de siempre. El agente es pequeño. | Necesita `ITargetDriver` en el engine, que es fase posterior. Cada operación de fichero pasa por la red (hay que agrupar). |
| **C. Copia delegada al engine remoto** | Este PC manda «copia esto», y el engine del otro PC lee el origen por SMB y escribe. | Reutiliza el engine remoto tal cual. | **Rompe «un solo lector por volumen»:** el volumen de origen tendría lectores en dos procesos que no se conocen. Los contadores del destino viven en otro engine. Se descarta. |

`IEngineIo` **no es el vehículo**: es interno, solo observa la E/S para las pruebas (simular lentitud
o fallos) y no sustituye la escritura. Un destino remoto necesita un driver de verdad.

**Propuesta:** A en las primeras fases (el agente solo da dispositivos y avisos) y B cuando se
aprueben los drivers. C queda descartada.

### El driver remoto (opción B)

El engine gana el punto de extensión previsto en el plan, `ITargetDriver`, con un driver de serie
que hace lo de hoy (`FileWriter` sobre el sistema de ficheros) y otro remoto en un paquete aparte
(`Xpress.Engine.Remote`). Lo que el engine pide al driver, en esbozo:

| Operación | Qué hace el agente |
|---|---|
| `Probe()` | ¿Existe la raíz del dispositivo y responde? Sustituye a `IDeviceProbe` para este destino. |
| `Stat(rutas)` en lote | Tamaño y fecha de muchos ficheros en una ida y vuelta, para `SkipIdentical`, el espacio libre y comprobar al mover. |
| `OpenPart(ruta, tamaño, fecha)` | Crea las carpetas y abre `ruta.xpart`. Nunca crea la raíz. |
| `Write(id, posición, bloque)` | Escribe en el parcial, con el volcado periódico de cada sistema. |
| `Complete(id, verificación)` | Vuelca, comprueba tamaño (o hash), renombra al nombre final y fija la fecha. Responde con lo que quedó en disco. |
| `Abort(id)` | Cierra y borra el `.xpart`. |
| `Marker(leer/escribir/borrar)` | La marca de sesión en la raíz. |
| `List`, `Rename`, `Delete` | Para el explorador. Solo si el dispositivo lo permite (`delete-allowed`). |

Reglas:

- **Rutas.** El engine trabaja con rutas relativas a la raíz y el driver las manda siempre con `/`.
  El agente las traduce a su sistema y **rechaza** las absolutas, las que llevan `..`, las que salen
  de la raíz por un enlace y los nombres que su sistema no admite (`CON`, `aux`… en Windows; `:` en
  macOS). Un nombre imposible es un `FileFailed` con su motivo, no un reintento.
- **Capacidades.** El driver declara lo que puede: `Buffered` sí, `Unbuffered` no (de momento),
  `Verify.Size` sí, `Verify.Hash` según la versión del agente. Una configuración imposible se rechaza
  al hacer `AddTarget`.
- **Contención en el otro PC.** Como cada PC tiene su app, el disco remoto puede ser a la vez destino
  de la app de ese PC y de la de este. El agente da a cada dispositivo un **arriendo** exclusivo:
  mientras una app escribe en él, las demás (incluida la del propio PC, cuyo engine pasa a verlo
  como destino ocupado) reciben «dispositivo ocupado por <equipo>». Sin arriendo no se escribe. Así
  se cumple «nunca dos transferencias hacia el mismo fichero» también entre apps.

### El protocolo de datos

- **Transporte:** una conexión **TCP + TLS 1.3** por destino remoto, con el certificado fijado y el
  token. QUIC solo se valorará después: en .NET necesita `msquic`, que no viene en macOS ni en todos
  los Linux, y TCP basta en una LAN.
- **Tramas** binarias, con longitud delante: `OPEN`, `DATA(id, posición, longitud)`, `COMPLETE`,
  `ABORT`, `ACK`, `CREDIT`, `PING` y `ERROR(código)`. Los códigos son los `ReasonCode` del engine, así
  que la razón llega traducida igual que en local.
- **El bloque del pool se libera al enviarlo:** cuando `SslStream.WriteAsync` vuelve, los bytes ya
  están en el búfer del socket y el bloque puede volver al pool (una referencia menos, como cualquier
  escritor). El contador de referencias se fija antes de publicar el bloque, como siempre.
- **Control de flujo por créditos.** El agente concede créditos en bytes (por defecto 64 MB, el
  retraso de `Read.Shared()`) y los repone al escribir. Sin créditos, el escritor remoto espera con su
  `CancellationToken`, sin sondeo. Así la red lenta se comporta como un disco lento: aplica
  `SlowTargetPolicy.Wait` y la RAM local respeta `ProcessRam`.
- **Lo que cuenta.** El progreso avanza con los `ACK` de bytes escritos, no con lo enviado. El
  fichero solo cuenta como entregado cuando `COMPLETE` responde con su nombre final, tamaño y fecha.
  Así los contadores siguen diciendo lo que hay en el dispositivo.
- **Verificación.** `Size` la hace el agente al completar. `Hash` (fase posterior): este PC calcula
  el hash al leer, el agente lo calcula sobre lo que escribió y vuelve a leer, y el engine compara
  antes de dar la orden de renombrar.

### Desconexión

La regla de siempre: **un destino desconectado nunca gasta reintentos ni pierde su sesión.**

- Hay desconexión si el socket se cae, si faltan 3 `PING` seguidos (por defecto cada 2 s; 5 por wifi, ver sección 5), si el
  agente avisa de que el dispositivo se quitó o si responde `TargetUnavailable`.
- El driver lo comunica al engine con el mismo `ReasonCode.TargetUnavailable` que usa hoy
  `FileWriter`. El destino pasa a **Desconectado**, con su cola, su % y su media intactos. Los demás
  destinos no se enteran.
- **En el agente:** si pierde la conexión, mantiene el arriendo durante un plazo (por defecto 60 s) y
  después cierra y **borra los `.xpart` abiertos**. Con `Resume.Restart`, el fichero cortado se copia
  entero al volver. Nunca queda un fichero con su nombre final sin `COMPLETE`.
- **Al volver:** `RemoteDeviceProvider` lo vuelve a listar, el cliente hace `AddTarget` con la misma
  identidad y el engine lo reengancha por la marca de sesión o por identidad más ficheros, con las
  reglas de siempre. Una IP nueva no importa: el agente se reconoce por su certificado.
- **Corte de red con el disco intacto** y **disco quitado en el otro PC** se tratan igual:
  desconexión. El aviso del agente solo cambia el texto que ve el usuario.

### Rendimiento

- No se promete velocidad. Antes de decir que el agente rinde igual o más que SMB, se mide con la TUI
  (`--bench`) en una red de 1 GbE, contra la misma carpeta por SMB.
- Lo previsible: TLS 1.3 con AES por hardware cuesta poco en la CPU. La ganancia del agente es
  control y datos reales del dispositivo, no necesariamente bytes por segundo.
- Con miles de ficheros pequeños, el coste está en las idas y vueltas: `Stat` en lote, varios `OPEN`
  en vuelo por conexión y los `COMPLETE` encadenados sin esperar uno a uno. Nada bajo
  `CopyEngine.Sync` puede esperar a la red.

## 4. Mensajes entre las apps

Como todas las apps son iguales, los mensajes van en los dos sentidos: cada app se suscribe al
`/agent/events` de cada app emparejada. Un único canal por pareja y sentido, que se reconecta solo:

| Aviso | Qué hace la app de este PC |
|---|---|
| `DeviceAdded` / `DeviceRemoved` | Actualiza la lista sin esperar al sondeo. |
| `DeviceLow` (poco espacio) | Lo enseña junto al destino. |
| `DeviceBusy` (otro equipo o la app local tiene el arriendo) | Explica por qué no se puede activar. |
| `AgentStopping` (se apaga o reinicia) | Desconexión limpia y anunciada, sin esperar a los `PING`. |
| `PairingRevoked` | Borra el token y quita el equipo de la lista. |
| `CopyingToYou` / `CopyFinished` (equipo, dispositivo, ficheros) | La otra app avisa de que copia en uno de mis discos. Mi app lo enseña junto al dispositivo («pc-tienda está copiando aquí, 12 de 40»), sin poder tocar esa copia. |

- Los avisos llevan un **código y sus datos**, nunca texto libre del otro equipo. La app los traduce
  a su idioma con sus propios textos y los pinta como texto plano.
- **«Hoy» remoto:** `GET /agent/today` devuelve el «Hoy» del otro PC (lo que se copió allí, por su
  app o recibido por el agente), en el mismo formato que `/api/today`. La app de este PC puede
  enseñarlo en una pestaña por equipo. El agente apunta en su historial lo que recibe como
  «recibido de <equipo>», para que el usuario del otro PC sepa qué entró en sus discos.
- El «Hoy» de este PC no cambia: lo copiado a un destino remoto se apunta aquí como cualquier otro
  destino, con el nombre del equipo.

## 5. Wifi

Por wifi, las apps se comunican igual que por cable si los dos PC están en la **misma red IP**: todo
va por TCP y TLS, que no distinguen el medio. Lo que cambia es lo que puede fallar.

| Caso | Qué pasa | Qué hace la app |
|---|---|---|
| **Aislamiento de clientes** (redes de invitados, hoteles, algunos routers) | Los equipos no se ven entre sí: ni mDNS ni conexión directa. | Si el alta a mano no conecta y el equipo está en la misma subred, dice «Esta red no deja que los equipos se vean entre sí (aislamiento de clientes). Usa otra red o desactívalo en el router». Nunca lo da como «equipo apagado». |
| **mDNS filtrado** (mesh, wifi de empresa) | No aparece en «Equipos en la red», aunque se pueda conectar. | Alta a mano por `IP:puerto`. Si al router le da por cambiar la IP, el equipo se reconoce igual por su certificado: la app prueba la última IP conocida, luego mDNS, y si no, pide la nueva IP sin volver a emparejar. |
| **Cortes cortos** (roaming entre puntos de acceso, microcortes) | El socket se cae o faltan `PING`. | Es desconexión: no gasta reintentos y la sesión sigue. El plazo de `PING` tiene un valor más tolerante para wifi (por defecto 3 fallos × 2 s por cable, 5 × 2 s por wifi; la app sabe por qué interfaz sale). El agente mantiene el arriendo 60 s, así que un corte de pocos segundos solo cuesta recopiar el fichero que se cortó. |
| **Velocidad baja o variable** | Un destino por wifi va mucho más lento que uno por cable. | Con los créditos, se porta como un disco lento: con `SlowTargetPolicy.Wait` acumula hasta su tope de RAM y no frena a los demás mientras quede RAM. La UI enseña «por wifi» junto al destino. Antes de recomendar nada, se mide con `--bench` (wifi 5 y wifi 6, cerca y lejos del router). |
| **Un equipo por cable y otro por wifi** | Misma red IP: funciona. | Nada especial. El límite es el tramo de wifi. |
| **Sin router: punto de acceso de un portátil** | Los dos equipos quedan en la misma red IP. | Debería funcionar como cualquier red. Se prueba en macOS (Compartir Internet) y Windows (Zona con cobertura inalámbrica móvil), que a veces aíslan a los clientes. |
| **Sin router: Wi-Fi Direct** | No hay red IP común sin configurarla en el sistema. | **No se cubre.** Si se quiere, sería otra fase con código de cada sistema. |
| **Teléfonos y tabletas por wifi** | No tienen la app ni el servidor. | **No se cubre.** Sería otro proyecto: una app móvil que haga de agente, o un driver de otro tipo. |

Seguridad por wifi: nada cambia. Una red wifi compartida es justo donde el TLS con certificado fijado y
el código atado al canal importan más. El agente solo escucha en redes marcadas como privadas por
el sistema, nunca en una pública.

## 6. Fases

Ninguna fase se empieza sin aprobarla. R3 y siguientes dependen de que se aprueben los drivers, que
CLAUDE.md deja para más adelante.

| Fase | Contenido | Toca el engine | Terminado cuando |
|---|---|---|---|
| **R0** | Este documento | No | Revisado y aprobado |
| **R1** | Modo agente en el servidor: puerto TLS, certificado, emparejamiento con código, token, revocar. mDNS y alta a mano. `RemoteDeviceProvider` de solo lectura. La UI enseña los dispositivos remotos; se copia por SMB si el disco tiene un recurso registrado. | No | Tests del Host con dos servidores en el mismo PC: emparejar, código caducado o erróneo, certificado cambiado, revocar, lista que no espera a un agente colgado |
| **R2** | Avisos por `/agent/events` y «Hoy» remoto. Unir la carpeta SMB con el dispositivo del agente (sin duplicados). | No | Tests con un agente falso: avisos en orden, reconexión del canal, un aviso desconocido se ignora |
| **R3** | `ITargetDriver` en el engine (driver local de serie, con la batería completa sin cambios), `Xpress.Engine.Remote` con el driver y el protocolo de datos, y el arriendo en el agente. | **Sí** | Batería completa varias veces seguidas. Tests nuevos con un agente en proceso: copia byte a byte, corte a mitad (sin reintentos gastados, `.xpart` borrado, fichero entero al volver), créditos con agente lento (los demás destinos no se frenan), nombres imposibles, `StressTests` con un destino remoto. Benchmark contra SMB. |
| **R4** | Explorador remoto (listar, renombrar, borrar), mover con destino remoto, `Verify.Hash` | Sí | Tests de cada operación y del mover con un destino remoto desconectado |
| **R5** | El PC remoto como **origen** (`ISourceReader` remoto, un lector por volumen remoto con clave `agent:<id>/<volumen>`), QUIC si las medidas lo justifican, `Resume.Checkpoint` remoto | Sí | Por definir al llegar |

### R1: lo hecho (8-12-2026)

En `src/Xpress.Engine.Host/Services/Network` y `Endpoints/NetworkEndpoints.cs`; el servidor lo
activa solo (`--agent-port 5200`, `--no-network` para apagarlo; si el puerto está ocupado arranca sin red).

- Puerto TLS 5200 con certificado ECDSA propio, fijado por huella. Por ese puerto solo se sirve
  `/agent/…`, y `/agent/…` nunca se sirve por el puerto local.
- Código de 8 caracteres, 5 min, un solo uso, se quema a los 5 fallos. Nunca viaja: se manda
  `HMAC(código, huella vista | id)`, así que un intermediario con otro certificado no puede usarlo.
- Emparejar es mutuo: cada lado recibe un token para llamar al otro. Quitar lo quita en los dos.
- Los discos del otro equipo salen en Dispositivos («DATOS (D:) · PC-SALA»), solo para verlos
  (raíz `agent://…`, no se enganchan como destino). La lista nunca espera a un equipo que no responde.
- Pantalla «Equipos en la red» en Ajustes: código, equipos vistos, emparejar, buscar por IP, quitar.
- 7 tests del Host con dos servidores en el mismo equipo.

Diferencias con lo diseñado, a revisar:
- **Descubrimiento por difusión UDP (puerto 5201)** en lugar de mDNS: sin dependencias y suficiente
  en una red doméstica. mDNS queda pendiente. Si la red no deja difundir, se añade por IP.
- **Tokens en `network/peers.json`** de la carpeta de datos, no en DPAPI, Keychain o libsecret (pendiente).
- Copiar por SMB a un disco remoto con recurso registrado: pendiente (R2/R3).

### R3-lite: copiar a un disco de otro equipo (8-12-2026)

Adelantado para poder probar la copia entre dos equipos sin esperar a SMB:

- Los discos de un equipo emparejado salen **visibles desde el principio** y se enganchan solos
  como destino, igual que un disco local. En la página «Red» cada disco tiene su casilla «Destino».
- El destino usa `RemoteTargetDriver` (un `ITargetDriver`): cada operación del engine es una
  llamada TLS a `/agent/fs/*` del otro equipo, que escribe con `FileSystemTargetDriver` en su
  disco. Vale todo lo de un disco local: `.xpart`, renombrar al final y marca de sesión.
- Escritura siempre en búfer (sin `Unbuffered`), en trozos y sin escribir en desplazamiento;
  sin `FileSystem`, así que mover y espejo no van a discos de otro equipo todavía.
- La raíz local del destino es una ruta que nunca existe (`xpress-remote/<equipo>/<hash>`): solo es
  la clave. Si el otro equipo no responde, el disco «no está» y el destino pasa a desconectado.
- El agente solo escribe en discos que enseña y nunca fuera de su raíz (rutas relativas sin `..`).
- Solo se enseñan (y solo se puede escribir en) los discos marcados «Visible» en su propio equipo.
- El explorador entra en un disco de otro equipo: el engine usa `ITargetBrowser` del driver cuando
  no es una carpeta de este equipo (mirar, buscar, carpeta nueva, renombrar, borrar), con los mismos
  estados y contadores. Sin vigilancia: la interfaz relee la carpeta de vez en cuando.
- El equipo que recibe ve en «Red» quién le copia, a qué disco, el fichero y lo recibido, y una nota
  en el registro al empezar cada tanda.
- Tests: `NetworkTests.Files_are_copied_byte_by_byte_to_a_disk_of_another_computer`,
  `NetworkTests.A_disk_hidden_on_its_computer_never_reaches_the_other` y `BrowserDriverTests`.

### Siguiente: control remoto

Cada app hace lo suyo y las demás le mandan acciones: ver, controlar, copias delegadas y copias a otro
equipo hechas por el equipo de los destinos. Diseño en `diseno-control-remoto.md` (fases C1–C5).

## 7. Riesgos

### Firewall y red

- **Windows:** abrir el puerto pide permiso al Firewall de Windows. El instalador añade una regla
  solo para el perfil **privado**; en una red pública el agente no escucha y lo dice.
- **macOS:** el cortafuegos de aplicaciones pregunta la primera vez; el ejecutable tiene que estar
  firmado para que no pregunte en cada versión.
- **Linux:** `ufw` o `firewalld` no se tocan solos; la app explica el comando.
- **mDNS no cruza subredes** y muchas redes de empresa o de invitados lo bloquean: siempre hay alta a
  mano por `IP:puerto`.
- **Wifi:** aislamiento de clientes, mDNS filtrado, cortes cortos y velocidad variable; ver
  sección 5.

### Versiones

- `hello` negocia la versión de protocolo (mínima y máxima de cada lado) y las capacidades. Si no hay
  una común, la app enseña «Actualiza Xpress en <equipo>» y no engancha nada. Nunca se adivina.
- Las capacidades nuevas (hash, checkpoint, explorador) se activan solo si el agente las declara.
- Cambiar el formato de una trama sube la versión de protocolo; nunca se cambia el significado de un
  campo existente.

### Seguridad

- **Apagado por defecto** y, encendido, solo TLS 1.3 con certificado fijado y token por
  emparejamiento. Nunca hay nada abierto en la red sin autenticar, salvo `/agent/pair`, con límite de
  intentos y código de un solo uso.
- **Lo mínimo expuesto:** solo los dispositivos que el usuario remoto marca como compartidos. El disco
  del sistema nunca está compartido por defecto. Borrar solo si el dispositivo lo permite.
- **Rutas:** se validan en el agente (sección 3), nunca solo en la app. Un cliente malicioso con token
  robado no puede salir de la raíz de un dispositivo compartido.
- **Token robado:** se revoca desde el agente. El token solo sirve con el certificado de la app
  emparejada (el agente comprueba los dos).
- **Denegación de servicio:** límite de conexiones por equipo y de arriendos abiertos. Un cliente que
  no lee sus `ACK` pierde la conexión.
- **Registro:** el agente apunta quién emparejó, quién escribió qué y quién borró, con fecha, en su
  historial.
- **Usuario del proceso:** el agente corre con el usuario que lo instala, nunca como administrador ni
  root. Lo que ese usuario no puede escribir, el agente tampoco.

### Engine

- `ITargetDriver` toca el camino de escritura, el más sensible. El driver local de serie tiene que
  dejar el comportamiento exactamente igual: misma batería, mismos tiempos medidos.
- `Root` deja de ser siempre una ruta del sistema. Todo el engine que hoy hace `Directory.Exists`,
  `Path.Combine` o lee la raíz directamente tiene que pasar por el driver. Hay que inventariarlo antes
  de R3 (explorador, índice, marca, mover, planificador, espacio libre).
- Un `Stat` por fichero rompería la regla de escala con decenas de miles en cola: siempre en lote y
  fuera de `CopyEngine.Sync`.

## Preguntas abiertas

1. Decidido: la app completa en cada PC, todas iguales y comunicándose entre ellas. Queda por
   decidir si también se quiere el servidor sin ventana como servicio del sistema; en ese caso el
   código de emparejamiento se enseña por consola con `xpress-engine-server --pair`.
2. ¿Basta el código atado al canal o se quiere PAKE desde el principio?
3. ¿Qué pasa si el usuario del PC remoto quiere usar el disco mientras este PC copia en él? Con el
   arriendo, su app ve «ocupado por <equipo>». ¿Debe poder quitarle el arriendo (este PC lo vería como
   desconexión)?
4. ¿El PC remoto como origen (R5) interesa de verdad, o basta copiar hacia él?
5. ¿Nombre del paquete: `Xpress.Engine.Remote` o dentro de `Xpress.Engine.Devices` y del Host?
