# Documentación

## Vigente

| Documento | Para qué |
|---|---|
| [`../README.md`](../README.md) | Qué es y un ejemplo mínimo |
| [`arquitectura.md`](arquitectura.md) | Cómo están hechos los motores y los **valores por defecto**. **Empieza aquí** para cambiar algo |
| [`api.md`](api.md) | Las reglas y las rutas de la API; el contrato es [`openapi.json`](../src/Xpress.Engine.Server/openapi.json) |
| [`pipe.md`](pipe.md) | Pedir una copia desde la shell |
| [`site/`](site/index.html) | La web: cada motor, por qué es así y la API, en español e inglés |
| [`pendientes.md`](pendientes.md) | Lo que falta y ya está decidido cómo hacer |

## Planes sin hacer

En [`planes/`](planes). No se implementan sin pedirlo. Se escribieron para el motor anterior: hay que repasarlos antes.

| Documento | Estado |
|---|---|
| [`plan-aot.md`](planes/plan-aot.md) · [`NATIVEAOT-VS-RUST.md`](planes/NATIVEAOT-VS-RUST.md) | Opinión sobre NativeAOT y el estudio del que sale |
| [`plan-deshacer.md`](planes/plan-deshacer.md) | Solo diseño |
| [`plan-transparencia.md`](planes/plan-transparencia.md) | La ventana transparente de la app de ejemplo: se probó y se quitó |
| [`diseno-moviles.md`](planes/diseno-moviles.md) | Celulares por MTP: hecho en Windows; quedan macOS y Linux |
| [`diseno-agente-remoto.md`](planes/diseno-agente-remoto.md) · [`diseno-control-remoto.md`](planes/diseno-control-remoto.md) | Borradores |

## Historia

En [`historia/`](historia). Sirve para saber por qué algo es así; **no describe el código de hoy**.

| Documento | Qué es |
|---|---|
| [`motor-nuevo/`](historia/motor-nuevo) | Los planes con los que se rehízo el motor (diciembre de 2026) y un estudio descartado |
| [`diseno-engine.html`](historia/diseno-engine.html), [`memoria.md`](historia/memoria.md), [`rendimiento.md`](historia/rendimiento.md), [`proceso-animado.html`](historia/proceso-animado.html) | El motor anterior: su diseño y lo que se midió |
| [`plan-engine.md`](historia/plan-engine.md), [`plan-pausa.md`](historia/plan-pausa.md), [`estudio-copier.html`](historia/estudio-copier.html), [`estudio-copier-2.md`](historia/estudio-copier-2.md) | De dónde salió |

## Glosario: español ↔ código

Los textos y la documentación van en español; el código, en inglés.

| En español | En el código |
|---|---|
| tirar, tirada | `CopyEngine.Copy`, `CopyJob` (`JobId`) |
| destino | `CopyTarget` (`TargetId`) |
| transferencia (un fichero hacia un destino) | `TransferInfo` (`TransferId`) |
| comando, hecho, efecto, turno | `ICommand`, `IFact`, `IEffect`, `Turn` |
| entregado (lo que hay en el dispositivo) | `TargetContents`, `Inventory` |
| «No caben» | `NoRoom` |
| lector (uno por volumen de origen) | `CopyReader`; por dentro, `ReaderTurns` y `SharedReadWorker` |
| lectura compartida / aislada | `ReadMode.Shared` / `ReadMode.Isolated` |
| ayudante (otro disco que lee lo mismo) | `Helper` |
| trozo | chunk (`EngineOptions.SharedChunk`) |
| pequeños (copia directa) | `SmallFileCopy.Direct` |
| parcial | el fichero `.xpart` (`PartNames`) |
| estructura (dónde queda lo tirado) | `StructureMode`, `StructureRules` |
| Copiar / Diferencias / Espejo / Sincronización | `CopyMode.Copy` / `Differences` / `Mirror` / `Sync` |
| quitar tirando | `Removals` (API), `RemovalPlan` (explorador) |
| marca de sesión | `.xpress-session` |
| sesión guardada (para retomar) | `SavedSession`, `Features/Session` |
| lista de trabajo | `WorkList` |
| foto (estado para la interfaz) | `EngineSnapshot` |
| pausa de dentro (no se ve ni corta) | `MomentaryPause` |
| atasco (disco que no responde) | `IoGuard`, `EngineOptions.StallTimeout` |
| celular | teléfono por MTP (`MtpPhone`, `MtpTargetDriver`) |
| código de razón | `ReasonCode` (el texto, en `Strings*.resx`) |
