# F15 adelantada — El explorador, en su librería (`Xpress.Engine.Explorer`)

**Decidido por el usuario el 22-12-2026:**

- El explorador va **antes del corte**.
- Hace **lo que hace un explorador de archivos**, y además lo particular de la app.
- Sirve para **pantalla partida y varios paneles**, como RustyFiles, Total Commander o Directory Opus: herramientas para manejar archivos,
  con nuestro motor detrás como ventaja.
- **Notar lo que cambian otros programas es de otra librería** (`Xpress.Engine.Observer`), que no conoce ni el motor ni el explorador. El
  explorador la escucha.

## La idea

Tres cosas distintas, que en el viejo eran una (`Target.Explorer`):

| Cosa | En la mesa | Cuántas hay |
|---|---|---|
| `Device` | El disco, la memoria, el celular | Uno por aparato, por muchos paneles que lo miren |
| `Panel` | Media pantalla, una pestaña | Los que quiera la interfaz. Solo sabe dónde está y por dónde ha pasado |
| `CopyView` | Lo que el motor está copiando | Una. Se ve encima de cualquier carpeta, sin abrirla de forma especial |

De ahí salen las decisiones:

1. **Las rutas son siempre completas.** Dos paneles hablan de lo mismo aunque miren discos distintos, y pegar de uno a otro es dar dos rutas.
2. **Un disco colgado se pregunta una vez**, no una por panel. Su cola de cambios también será una: un disco hace una cosa pesada cada vez.
3. **El motor es una ventaja, no un requisito para mirar.** Si una carpeta es de un destino, se ve cómo va su copia; si no, es una carpeta.
4. **La interfaz no está aquí**: miniaturas, atajos, qué está seleccionado, abrir con un programa.

La app de hoy trabaja con rutas dentro de un destino: las une y las comprueba el Host, que es quien recibe peticiones de fuera.

## Qué trae

| Grupo | Qué | Paso |
|---|---|---|
| Mirar | Carpetas de cualquier disco, ordenar, ocultos, filtro rápido, buscar, atrás / adelante / subir, varios paneles | 1, hecho |
| Cambiar | Carpeta nueva, renombrar, borrar (a la papelera o del todo) en segundo plano y cancelable | 2, hecho |
| Pasar de un panel a otro | Copiar, cortar y pegar, duplicar; al instante dentro del mismo disco; si ya existe: reemplazar, saltar, guardar los dos | 3, hecho |
| Saber | Propiedades y tamaño de carpetas, memoria de lo visto, índice por adelantado, modo virtual, carpetas que se saltan | 4, hecho |
| Herramientas | Renombrar muchos con una regla y vista previa; comparar los dos paneles y dejarlos iguales; seleccionar por patrón; todo lo de dentro en una lista; duplicados; sumas de comprobación | 5, hecho |
| De la app | Quitar tirando, con vista previa | 6, hecho |
| Celular | Lo mismo por MTP; lo pendiente se ve y espera su turno | 7, hecho |
| Escala | Carpetas de decenas de miles, copiando a la vez, contra el viejo | 8, hecho |

**Lo que el motor añade y los demás no tienen:** pegar en varios discos a la vez leyendo una sola, seguir tras un apagón o un desenchufe,
borrar mientras se copia sin cortar un fichero, y saber qué falta sin salir del panel.

**Para más adelante, si se pide:** entrar en un zip, partir y unir, FTP o nube, etiquetas, y deshacer (`docs/planes/plan-deshacer.md`).

## Cómo se reparte

| Carpeta | Qué |
|---|---|
| raíz | `FileExplorer`, la entrada (recibe y pasa), `Panel` y `FilePath` |
| `Contract/` | Lo que se da y se recibe |
| `Views/` | Mirar: juntar lo del disco con lo de la copia, ordenar, buscar |
| `Copies/` | Lo único que habla con el motor |
| `Changes/` | Cambiar: nombres, borrar, carpetas vacías y la lista de lo que se hace por detrás (`Operation`) |
| `Tools/` | Las herramientas para muchos archivos (`FileExplorer.Tools`) |
| `Devices/` | Lo único que toca un disco; cada clase de aparato, la suya |

Lo vigila `ExplorerArchitectureTests`: solo la API del motor, el disco solo en `Devices/`, ficheros cortos.

## Lo que se ha añadido al motor

- `CopyTarget.WorkInAsync(carpeta)`: su lista de trabajo en una carpeta, resumida. Traer la entera en cada vistazo no vale con miles en cola.
- `CopyEngine.VolumeOf(ruta)`: en qué disco está. Ya lo sabía; ahora se le puede preguntar.
- `CopyEngine.TreeAt(ruta)`: borrar en ese disco con sus rarezas ya resueltas. Sin permiso, en macOS ahora es «sin permiso» y no un error cualquiera.
- `CopyEngine.CopyFiles(lista)`: copiar cada fichero a un sitio ya decidido. El motor ya lo hacía por dentro (clonar, seguir una sesión); ahora
  también mueve, y mira los orígenes sin parar la escritura.
- `CopyEngine.OpenEvents()`: los eventos, para quien quiere saber si le queda alguno por leer. Y `TransferInfo` lleva la fecha del fichero.
- `CopyEngine.Preview`: lo que haría una tirada sin hacerla. La vista previa de igualar, que ya estaba, y `PlacesAsync`: dónde caería cada fichero.

## Cómo cambia (paso 2)

- **Borrar es una `Operation`**: vuelve al momento, se ve cómo va y se cancela. Un disco borra una cosa cada vez, pidan los paneles que pidan;
  dos discos, a la vez. Crear y cambiar de nombre no esperan turno.
- **El permiso del motor se pide en un solo sitio** (`CopyGuard`). Lo que se copia no se toca, ni la carpeta de un destino. Mientras dura, la
  escritura a ese destino espera sin cortar nada.
- **Lo que no se deja no detiene lo demás**: se insiste 30 s (10 en Windows) y se dice. Sin permiso no se insiste.
- **La papelera la enchufa la app**. Si un disco no tiene, falla: nunca se borra del todo a cambio.
- **Quitar las carpetas que quedan vacías es opcional** (`DeleteOptions.CleanUpTo`): la app de hoy lo hace, un explorador normal no.
- El truco del viejo con los «._» huérfanos no hace falta: en macOS 27 ya se borran por su nombre (medido con una imagen exFAT). Sin mirar en uno anterior.
- **Límite conocido:** la escritura solo espera si lo que se borra está dentro de un destino. Si el destino es una carpeta y se borra otra del
  mismo disco, van a la vez.
- Las pruebas no pueden tocar nada fuera de la carpeta temporal: lo impide `TestDisk`.

## Cómo se pega (paso 3)

- **El explorador decide a dónde va cada cosa y con qué nombre; el motor copia.** Un explorador lo copia todo: lo oculto, lo vacío y las
  carpetas sin nada, que tirando a un destino se omiten.
- **Mover dentro del mismo disco es al momento.** A otro disco, el origen se quita cuando el destino lo tiene completo y asegurado.
- **A varias carpetas a la vez** se lee una sola vez, y un disco lento o en pausa no frena a los demás.
- **Si ya existe:** por defecto se guardan los dos («Fotos (2)»). También saltar o reemplazar: dos carpetas se juntan, y una carpeta nunca sustituye
  a un fichero ni al revés. `ClashesAsync` dice antes qué choca, para preguntar.
- **Reemplazar reemplaza:** solo se salta lo que tiene el mismo tamaño y la misma hora exacta.
- **El disco en que se pega pasa a ser un destino del motor**, sin marca de sesión (`ExplorerOptions.TargetFor`), y sigue siéndolo.
- Un enlace a otra carpeta no se copia, y se dice. Un disco entero no se pega: se pega lo de dentro.
- Idea sin hacer: en APFS, duplicar un fichero grande podría ser instantáneo (el sistema comparte los datos). Hoy se copia.

## Lo que se sabe (paso 4)

- **Cada disco recuerda sus carpetas leídas** (`FolderMemory`, 20.000 por defecto) y se pone al día con todo lo que hace la app, también lo que
  copia el motor (`CopyWatch`). Lo que hacen otros programas no lo sabe.
- **Modo virtual** (`DiskView.FromMemory`): mirar, buscar y medir salen de ahí; solo se lee la carpeta en la que se entra y no se conoce. Lo que
  cambia algo (borrar, pegar) mira siempre el disco de verdad: en virtual, pegar podría pisar un fichero que no se sabía que estaba.
- **Sin modo virtual** se lee siempre el disco; lo recordado sirve para enseñar algo al momento (`RememberedAsync`) y para saber cuánto ocupa una
  carpeta sin entrar (`Entry.Size`), si se conoce todo lo de dentro.
- **Leer por adelantado es un ajuste por tipo** de dispositivo (discos y red, memorias, celulares), como en la app: nada, la raíz (por defecto),
  dos niveles o todo (`DiskView.Ahead`). En un dispositivo suelto solo se dice sí o no (`SetAheadAsync`). También van por tipo el modo virtual,
  las carpetas que se saltan y si se esconden (`DeviceViews`). Va de una en una, espera a lo que se borre y va despacio mientras se copia.
  `Learn` queda para pedirlo a mano.
- **Un panel se entera de lo que cambia otro** (`ReadChangesAsync`): una carpeta que cambia mil veces seguidas sale una.
- **Una carpeta sin permiso ya no parece vacía**: se dice, al abrirla, al medir, al pegar y al borrar. Lo demás sigue.
- No se recuerdan los parciales: en modo virtual, uno abandonado se ve solo la primera vez.

## Las herramientas (paso 5)

Lo que cambia algo se enseña antes y se puede retocar; lo que solo lee dice cómo va y se cancela.

- **Renombrar muchos**: plantilla (`{name}`, `{n:000}`, `{date}`, `{folder}`), buscar y reemplazar, mayúsculas y extensión. Los que chocan se marcan.
  Vale pasarse los nombres en redondo («a» por «b» y «b» por «a»), y lo que el motor entregó sigue contando.
- **Comparar los dos paneles e igualarlos**: hacia un lado, hacia el otro o los dos. Por tamaño y fecha, o byte a byte. En lo dudoso propone no
  tocar nada, y si en un lado no se pudo mirar no da por sobrante lo del otro. Lo que copia, lo copia el motor.
- **Seleccionar, filtrar y buscar por patrón**: `*.mkv; *.avi | *muestra*`. Con palabras, como antes.
- **Todo en una lista** (`FlattenAsync`), **repetidos** por su contenido y **sumas** (SHA-256, MD5…), también comprobar una lista guardada.
- Leer un fichero va a trozos de 4 MB y cada uno espera su turno en el disco: borrar no espera a que se lea entero.
- Al renombrar muchos en una carpeta, si uno se está copiando no cambia ninguno de esa carpeta.

## Quitar tirando (paso 6)

- `PlanRemovalAsync(rutas, destinos)` dice qué se quitaría y `Remove(plan)` lo hace. Dónde habría caído cada fichero lo dice el motor.
- Como en el viejo: solo se quita el que es el mismo (tamaño y fecha), lo que aún esperaba sale de la lista, lo que se copia se cancela, y las
  carpetas de la tirada se van si quedan vacías; en la que se soltó, no.
- **Diferencia con el viejo:** si lo tirado está en el propio destino, el fichero es el original y se queda. El viejo, según su código, lo borraría (sin probar).

## El celular (paso 7)

- **Se conecta por su dirección** (`Connect("mtp://serie/almacén", aparato, driver)`) y desde ahí es un panel más: mirar, buscar, medir, crear,
  renombrar, borrar, pegar en él y quitar tirando. Hoy el aparato es un puente de las pruebas sobre el driver MTP; en el corte lo implementa él.
- **Mientras sube un fichero, mirar no espera**: enseña lo último que se sabe, o dice que está ocupado. Nunca corta el fichero.
- **Lo que se le pide cambiar se hace al acabar ese fichero, antes del siguiente**, y mientras se ve ya en todos los paneles (`Entry.Edit`:
  creándose, cambiando de nombre, borrándose). A una carpeta que aún se está creando se le puede cambiar el nombre: se crea y se renombra.
- **Aprender espera** a que no se copie nada en él.
- **Lo que no puede, se dice** (`DeviceTraits`): copiar desde él y mover algo de carpeta. Como no guarda la fecha del origen, para saber si un
  fichero es el mismo solo cuenta el tamaño.
- Las rutas las parte y las une solo `FilePath`: el sistema no sabe partir una dirección. Lo vigila `ExplorerArchitectureTests`.
- Sin probar con un celular de verdad ni en Windows.

## La escala (paso 8)

Con 20.000 ficheros en cola en ese disco (en pausa), en el SSD del Mac. Lo vigila `SpeedTests`: salta si se va por encima de vez y media el viejo.

| | Viejo | Nuevo |
|---|---|---|
| Abrir una carpeta con 43.000 cosas | 91 ms | 155 ms |
| Abrir una pequeña de dentro | 0,4 ms | 0,3 ms |
| Buscar algo que no está | 115 ms | 161 ms |
| Buscar algo que sale mucho (500) | 9 ms | 172 ms |
| Borrar 5.000 | 233 ms | 260 ms |

El nuevo lee el disco cada vez; el viejo contesta con su índice. En modo virtual, el nuevo abre 40.000 en unos 90 ms y busca en 15.000 carpetas en
100 ms. Lo que se recuerda ocupa unos 36 MB por cada 100.000 ficheros. Renombrar 40.000 de una vez tarda 1 s en enseñar la vista previa.
Sin medir en un disco mecánico: ahí leer cuesta mucho más, y ayudan el modo virtual y aprender por adelantado.

Un destino del motor se observa entero, y ahí lo que se sabe vale: buscar ya no lee el disco. Con batería, en el mismo Mac, buscar algo que sale
mucho pasó de 253 ms a 64 ms, y lo que no está tarda 59 ms (el viejo, 164 ms).

## Lo que cambian otros

- **Qué se observa:** los destinos conectados del motor, enteros, y las carpetas abiertas en un panel. Un panel que ya no se enseña se cierra
  (`Dispose`). En modo virtual no se observa nada, y un celular no se puede.
- **Qué pasa:** se mira solo lo que cambió, se apunta y se avisa por `ReadChangesAsync`. Si era algo que el motor entregó y se borró, deja de
  contar; si cambió de nombre, sigue contando.
- **Lo que hace la app no se toma por ajeno** (`OwnChanges`): el sistema avisa también de eso, y no se vuelve a mirar.
- **Si el sistema pierde avisos** o el disco se va y vuelve, lo que se sabía deja de valer y el motor mira lo suyo entero.
- **No frena la copia:** 6.000 ficheros pequeños, 2.421 ms sin observar y 2.432 ms observando. Lo vigila `OutsideTests`.
- **En el historial del motor**, como en el viejo: lo que otro borra (`DeletedOutside`) si se sabía que estaba, y lo que otro copia
  (`CopiedOutside`) cuando lleva 3 s sin crecer y pasa de 1 MB. Un cambio de nombre no se anota; ir a la papelera del disco es borrarse. Lo
  entregado que se borra se anota siempre, una vez. Se ajusta con `RecordOutsideDeletes`, `RecordOutsideCopies` y `OutsideCopyMinBytes`.
- **Falta, y el viejo lo hace:** anotar lo que borra la propia app cuando no lo entregó el motor en la sesión.
- Se apaga con `ExplorerOptions.WatchOutside`. Probado en macOS; en Windows y Linux, no.

**Oráculo**: `ExplorerTests`, `BrowserDriverTests`, `RemoveDroppedTests`, `DeleteWhileCopyingTests`, `DeleteCancelTests`, `DeviceNameTests`, lo
del explorador de `MtpTargetDriverTests` y `PhoneExplorerTests`. Mismo escenario en los dos cuando el viejo también lo hace.
