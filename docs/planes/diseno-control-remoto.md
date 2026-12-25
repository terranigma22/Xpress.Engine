# Diseño: control remoto entre apps

> Escrito para el motor de antes del corte del 23-12-2026: las rutas y los nombres de clases pueden no existir ya. Repasarlo antes de hacerlo.

**Estado:** borrador para revisar (8-12-2026). Solo diseño: no se implementa nada sin aprobarlo.
Sigue a `diseno-agente-remoto.md` (R1 y R3-lite ya hechos: emparejar, ver discos, copiar a ellos y
explorarlos).

## La idea

**Se mandan acciones.** Cada app es dueña de sus discos y de su engine, y hace lo suyo. Las demás apps
emparejadas no tocan esos discos: le piden cosas («copia esto a tu disco B», «pausa ese destino»,
«¿cómo vas?») y es ella quien las hace, con su engine y sus reglas. Quien pidió solo ve el progreso.

Hoy, si desde Windows se copiara de un disco de la Mac a otro disco de la Mac, cada byte cruzaría la
wifi dos veces (Mac → Windows → Mac). Con acciones, la Mac copia entre sus propios discos a toda
velocidad y por la wifi solo viajan la orden y el progreso.

## La regla: cada equipo escribe en sus discos

**Cada app hace lo suyo.** La copia la hace siempre el equipo de los **destinos**: es quien escribe en
sus discos, con su engine, sus `.xpart`, su verificación y sus contadores. El equipo del **origen** solo
lee su disco y se lo sirve al que copia. La comunicación sirve para mandar las acciones (y, cuando el
origen está en otro equipo, los datos que se leen).

| Origen | Destinos | Quién hace la copia | Por la red viajan |
|---|---|---|---|
| Este equipo | Este equipo | Este equipo (como hoy) | Nada |
| Otro equipo | Ese mismo equipo | **Ese equipo** (copia delegada) | La orden y el progreso |
| Este equipo (Windows) | Otro equipo (Mac) | **La Mac**: recibe la orden y lee el disco de Windows por la red | La orden y los datos, una vez |
| Un equipo | Varios equipos | **Cada equipo destino** copia lo suyo; la orden se reparte | La orden a cada uno y los datos a cada uno |

Por qué el destino y no el origen:

- **Lo ve quien tiene los discos.** La copia sale en los Destinos de la Mac como cualquier otra, con sus
  contadores, su pausa y su «Hoy». Hoy (R3-lite) la Mac no ve casi nada de lo que Windows le escribe.
- **Los contadores dicen lo que hay en el dispositivo** porque los lleva el engine del equipo donde
  está el dispositivo, que también es el que nota un borrado o un disco que se quita.
- **Escribir es lo delicado** (`.xpart`, renombrar al final, marca de sesión, reenganche): se hace
  siempre con disco local, nunca por la red.
- **Leer por la red es lo fácil:** si se corta, se vuelve a pedir el trozo; el origen no cambia.

Lo que cuesta:

- **El engine tiene que saber leer un origen que no es una carpeta de este equipo** (un `ISourceReader`
  con driver, como `ITargetDriver` para los destinos). Es el único cambio del engine; R5 del diseño del
  agente ya lo preveía. El lector de ese origen tiene como clave `equipo + volumen`, así que **un solo
  lector por volumen de origen** se sigue cumpliendo dentro de cada equipo que copia.
- **Un origen hacia varios equipos se lee una vez por equipo destino** (cada uno lo lee para sí). En el
  equipo del origen, su agente sirve las lecturas de un mismo volumen de una en una, para no machacar
  el disco; si hiciera falta, puede guardar los últimos trozos para servirlos a varios.
- **Mover con el origen en otro equipo:** el que copia no borra nada que no sea suyo. Cuando todos los
  destinos tienen el fichero completo y verificado, se lo dice al equipo del origen, y es ese quien lo
  quita (con su papelera y sus reglas de «ante la duda, se queda»).
- **R3-lite (hecho) empuja**: hoy la app del origen escribe en el disco remoto con el driver remoto.
  Se queda como camino de reserva para equipos con una versión vieja, y como «Copiar» cuando el otro
  equipo no deja mandarle órdenes. El camino normal pasa a ser la orden.

## Acciones

Las acciones son las de la API local (`/api/...`), servidas a los equipos emparejados por el puerto TLS
con su token (`/agent/v1/...`). No todas: solo estas, y cada una con su permiso.

| Grupo | Acciones | Permiso |
|---|---|---|
| **Ver** | Foto (destinos, lectores, cola), registro, «Hoy», lista de trabajo de un destino | Ver |
| **Controlar** | Pausar y reanudar todo, un destino o un lector; cancelar; prioridad; quitar de la cola | Controlar |
| **Copiar** | Copiar, mover, espejo, clonar, con origen y destinos en este equipo o en equipos emparejados | Copiar |
| **Explorar** | Mirar, buscar, carpeta nueva, renombrar y borrar en sus discos (ya existe por `/agent/fs`) | Explorar (y «Eliminar» del disco) |
| **Elegir origen** | Recorrer las carpetas de los discos marcados como origen para elegir qué copiar | Origen del disco |
| **Servir lecturas** | Leer trozos de un fichero de un disco marcado como origen, para el equipo que copia | Origen del disco |

Lo que nunca se manda desde otro equipo: ajustes, emparejar o quitar equipos, cambiar la visibilidad
o los permisos de los discos, sesiones guardadas, recuperar trabajo tras un cierre. Eso solo lo hace
quien está delante del equipo.

### Rutas

Las rutas de una orden son **del equipo que ejecuta**, siempre referidas a un disco: `{disco, ruta
dentro del disco}`, nunca una ruta absoluta libre. El ejecutor comprueba, como hoy en `/agent/fs`:
disco visible (o marcado como origen), ruta relativa, sin `..`, sin salir de la raíz.

### Identidad de un trabajo

Cada trabajo apunta quién lo pidió: «pedido por ALEX-PC» o «pedido aquí». Se ve en la cola, en el
registro y en «Hoy» de los dos equipos. El id que devuelve el ejecutor (`jobId`) es el que usa quien
lo pidió para seguirlo, pausarlo o cancelarlo.

## Permisos

Dos niveles, los dos los decide solo quien está delante del equipo.

**Por disco** (en la página Red y en Dispositivos, como las casillas de hoy):

| Casilla | Qué deja | Por defecto |
|---|---|---|
| Visible | Que otros equipos lo vean y lo usen como destino (hoy) | Sí, menos el disco del sistema |
| Eliminar | Que otros equipos borren en él desde el explorador (hoy) | Como esté en este equipo |
| **Origen** (nueva) | Que otros equipos lean de él: elegir qué copiar y copiarlo a sus discos | No |

**Por equipo emparejado** (en su fila de la página Red):

| Nivel | Qué deja | Por defecto |
|---|---|---|
| Ver | Ver la foto, la cola, el registro y «Hoy» de este equipo | Sí |
| Copiar | Mandar a este equipo copias a sus discos, desde los suyos o desde otros equipos | Sí |
| Controlar | Pausar, reanudar y cancelar también lo que no pidió él | No |

Un equipo siempre puede pausar y cancelar lo que pidió él. Quien está delante del equipo siempre puede
con todo, venga de donde venga: el dueño del equipo manda.

## Lo que ve quien pide

- **Página Red → un equipo:** se abre su vista con las mismas piezas que la propia: sus destinos (con
  la vista compacta o detallada que se use aquí), sus lectores, su cola y su «Hoy». Lleva el
  nombre del equipo arriba y un color de acento distinto, para no confundirlo nunca con el propio.
- **Copiar desde otro equipo:** en el diálogo de copia, el origen se puede elegir «en ALEX-PC»; se
  recorren sus discos marcados como origen con el explorador. Los destinos se eligen como hoy, los de
  aquí o los de otros equipos.
- **Progreso:** la foto del otro equipo llega por un canal de eventos (`/agent/v1/events`, el mismo
  formato que `/api/events` más la foto cada segundo mientras se mira). Si no se mira, no se manda.
- **Cancelar es real:** «Cancelar» en una copia de otro equipo queda en «Cancelando…» hasta que ese
  equipo confirma que paró de verdad. Nada sigue por detrás.

## Lo que ve el equipo que ejecuta

- En la cola y en sus destinos, cada trabajo pedido desde fuera lleva «pedido por ALEX-PC».
- En el registro: «ALEX-PC pidió copiar Fotos (12 GB) de Datos a Warehouse», «ALEX-PC canceló…».
- En «Hoy»: lo copiado por orden de otro equipo se apunta aquí, como cualquier copia, con quién la pidió.
- Ya se ve hoy lo que otro equipo copia a mis discos (fila del equipo en Red, nota en el registro);
  esto lo completa con lo que otro equipo me pide copiar a mí.

## Si alguien se va

- **Se cierra la app que pidió:** el trabajo sigue en el equipo que lo hace, como si se hubiera pedido
  allí. Al volver, la vista de ese equipo enseña cómo va o cómo acabó («Hoy» lo tiene todo).
- **Se cierra la app que ejecuta:** pasa lo mismo que si se cerrara con un trabajo local: al volver,
  su recuperación lo ofrece a quien está delante. Quien lo pidió lo ve como «equipo no responde» y,
  al volver, el estado real.
- **Se va un equipo destino a mitad:** es el caso de hoy: su destino pasa a desconectado sin gastar
  reintentos y sigue al volver; los demás destinos no se frenan.

## Más posibilidades con la misma pieza

Una vez que las apps se mandan acciones, salen solas:

- **Copia a varios equipos de una vez:** «copia esta carpeta a los discos de la tienda y de casa»: la
  orden se reparte y cada equipo copia a los suyos.
- **Equipo sin pantalla:** un PC o NAS con `xpress-engine-server` sin ventana, manejado entero desde
  otra app.
- **Avisos cruzados:** «ALEX-PC terminó de copiar a Datos», «8GB (J:) en ALEX-PC está casi lleno»,
  «se quitó un disco con trabajo pendiente».
- **Recetas guardadas:** una copia habitual entre equipos («fotos del día de la Mac al NAS») guardada
  y lanzada con un clic desde cualquier app emparejada.
- **Repartir trabajo:** si dos equipos tienen copia del mismo origen, cada uno sirve a los destinos
  de su lado (más adelante; necesita saber que los orígenes son iguales).

## Fases

Ninguna se empieza sin aprobarla.

| Fase | Contenido | Terminado cuando |
|---|---|---|
| **C1 Ver** | Permiso «Ver». `/agent/v1/snapshot`, `/events`, `/today`, `/work`. Página Red → equipo: su vista, de solo lectura | Tests con dos servidores: la foto del otro cuadra con la suya; un equipo sin permiso recibe 403; una vista que no se mira no recibe nada |
| **C2 Controlar** | Pausar, reanudar, cancelar y prioridad de lo que pidió cada equipo, y de todo con «Controlar». «Pedido por» en la cola y el registro | Tests: cancelar remoto espera a que sea real; sin «Controlar» no se toca lo ajeno; quien está delante siempre puede |
| **C3 Copia delegada** | Casilla «Origen» por disco. Elegir origen en otro equipo y mandarle copiar entre sus discos. El trabajo sigue si se cierra quien pidió | Tests: copia byte a byte hecha por el otro equipo; por la red no pasan datos (se mide); cerrar quien pidió no la para; ruta fuera de un disco con «Origen» se rechaza |
| **C4 Copia a otro equipo por orden** | `ISourceReader` con driver en el engine (batería completa sin cambios) y lector remoto: el equipo destino lee el origen de otro equipo. Copiar de Windows a la Mac manda la orden a la Mac. Lo de varios equipos se reparte | Batería completa varias veces. Tests con tres servidores: byte a byte en cada destino; se corta el origen a mitad (el destino espera sin gastar reintentos y sigue); un solo lector por volumen en cada equipo; el agente del origen sirve un volumen de uno en uno |
| **C5 Lo demás** | Avisos cruzados, recetas, equipo sin pantalla | Por definir al llegar |

## Riesgos

- **Seguridad:** ahora otro equipo puede leer de los discos de este. Por eso «Origen» viene
  apagado y es por disco; las rutas se validan en el ejecutor; ajustes y permisos nunca se cambian
  desde fuera; todo lo pedido desde fuera queda en el registro con quién lo pidió.
- **Versiones:** `/agent/hello` lleva la versión y la lista de acciones que entiende; la interfaz no
  ofrece lo que el otro equipo no sabe hacer («actualiza la app en ALEX-PC para…»).
- **Confusión entre equipos:** la vista de otro equipo nunca se parece tanto a la propia como para
  confundirse: nombre arriba, acento distinto, y cada acción que borra o cancela dice en qué equipo.
- **Dos que mandan a la vez:** no es nuevo: el engine ya ordena las llamadas bajo su candado. La
  interfaz enseña quién pidió cada cosa para que se entienda lo que pasa.

## Preguntas abiertas

- ¿Se retira R3-lite (empujar) cuando C4 esté hecho, o se queda como reserva para versiones viejas?
- ¿«Copiar» por defecto en un equipo recién emparejado, o mejor apagado y que lo encienda el dueño?
- ¿La vista de otro equipo en la misma ventana (cambiando de equipo arriba) o en una ventana aparte?
- ¿Se puede pedir a otro equipo que active o quite un destino suyo, o eso es solo de quien está delante?
