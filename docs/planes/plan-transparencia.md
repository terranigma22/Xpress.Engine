# Preparar la app de Tauri para la transparencia

> Solo diseño, y de la app de ejemplo de antes del 23-12-2026: repasarlo antes de hacerlo.

## Context
Se hicieron (y se deshicieron el 15-12-2026, ver «Punto de partida») la ventana transparente de macOS (`hudWindow`, siempre activa) y el ajuste
Configuración › General › Transparencia (Ninguna/Poca/Media/Mucha, `applyGlass` en `src/theme.ts`).
Pero la interfaz está pensada para un fondo opaco: con cristal «quedan mal muchas cosas», no una
sola. El objetivo es que todas las vistas se vean bien con cualquier nivel de transparencia y en
claro y oscuro, sin tocar el aspecto sin transparencia.

Causa raíz (de `src/index.css`): los colores de superficie son opacos y están pensados para
pintarse sobre `--win` (`--side`, `--sel`, `--accent-soft`, `--line`, `--line-2`, y `--win` como
fondo de controles). Sobre cristal se ven como parches sólidos, líneas de otro tono y bandas.

Lo que se ve ahora (claro + Mucha, captura de la app real):
- **Material equivocado:** `hudWindow` es un gris oscuro también en claro, así que la ventana
  queda gris sucia y el texto gris sobre gris. Hay que usar un material que siga al tema
  (`underWindowBackground`, o `sidebar`) y dejarlo `active`.
- **Líneas blancas:** `--line` opaco (#e6e8ec) pinta franjas blancas entre filas y bajo la
  barra de herramientas.
- **Parches blancos:** el grupo de destinos de abajo a la derecha, el botón activo del riel
  (`--accent-soft`) y los bordes de los desplegables, opacos sobre el cristal.
- **Barra de título** clara y opaca sobre un cuerpo gris.
- **Contraste:** `--mute` e iconos deshabilitados se pierden.

## Enfoque
Arreglarlo con tokens, no selector a selector: en `:root.glass` los colores de superficie pasan a
ser tintes translúcidos de `--ink`/`--accent`, y las reglas usan esos tokens.

### 1. Revisión completa (antes de tocar nada)
- Abrir `http://localhost:5173` en el navegador integrado (la app de desarrollo ya corre con el
  servidor en 5199). Para simular el cristal: añadir la clase `glass` a `<html>` y un fondo
  colorido en `html` (imagen o degradado) desde la consola, solo para inspeccionar.
- Recorrer todas las vistas en claro y en oscuro y con Poca/Media/Mucha: Destinos (lista compacta
  y detallada), explorador y lista de trabajo, «Hoy»/historial, dispositivos, red, lectores,
  Configuración (todas sus pestañas), menús, diálogos (`Confirm`, `AliasDialog`), tooltips,
  aviso de recuperación, barra de progreso y barra de acciones.
- Apuntar cada fallo con captura.

### 2. Tokens de cristal (`src/index.css`)
- Nuevos tokens con su valor opaco de siempre fuera de `glass` y su versión translúcida dentro:
  - `--hover` (hoy `var(--side)` en `.tday:hover`, `.crumbs`, `.dicon`, `.sorth`, `.eparent`,
    `.search .clear`, `.stat .sico`) → `color-mix(ink 7%, transparent)`.
  - `--field` (fondo de `.dbtn`, `.folder`, `select`/`.txtin`, `.ename input`) → `--win` al ~50 %.
  - `--sel` y `--accent-soft` → `--accent` al ~22 % / ~15 % sobre transparente.
  - `--line` y `--line-2` → `--ink` al ~10 % / ~16 % sobre transparente.
- `.recovery`: mezclar `--warn` con transparente, no con `--win`.
- Menús, diálogos y tooltips (`--pop`): siguen opacos, para que lo de detrás no se lea.
- Sticky (`.lhead`, `th`, `.tabs`): ya llevan cristal con desenfoque; repasar que casen.
- Legibilidad: subir el contraste de `--mute` en `glass`; si «Mucha» no se lee bien sobre un
  escritorio claro, subir su opacidad (20 % → ~28 %) en `glassLevels` de `src/theme.ts`.

### 3. Barra de título integrada
La barra nativa opaca no casa con el cuerpo de cristal. En `tauri.conf.json`:
`"titleBarStyle": "Overlay"`, `"hiddenTitle": true`; en la página, una franja superior de ~28 px
con `data-tauri-drag-region` (en `.window`/riel de `App.tsx`) que deja sitio a los botones de la
ventana. Solo en macOS (`glassAvailable`); hace falta el permiso
`core:window:allow-start-dragging` en `capabilities/default.json`.

### 4. Lo que vea la revisión
Cualquier otro fallo de la revisión se arregla con el mismo criterio (token translúcido en
`glass`, nada de colores fijos nuevos).

## Archivos
- `samples/Xpress.Engine.Desktop/app/src/index.css` (casi todo)
- `src/theme.ts` (niveles), `src/App.tsx` (franja de arrastre)
- `src-tauri/tauri.conf.json`, `src-tauri/capabilities/default.json`

## Verificación
- `npm run build` y `cargo check`.
- Repetir el recorrido del paso 1 en el navegador integrado con la simulación: cero parches
  opacos, líneas uniformes, texto legible en los tres niveles y en claro y oscuro.
- En la app real (`run-dev.sh`): capturas de la ventana sobre el escritorio (claro y oscuro) y
  comprobar que se arrastra desde la franja superior y que «Ninguna» se ve igual que antes.

## Punto de partida
La primera versión (ventana transparente y ajuste Transparencia) se probó y se quitó porque la interfaz no estaba preparada. Este es su diff, para aplicarlo con `git apply` antes del paso 1:

```diff
diff --git a/samples/Xpress.Engine.Desktop/app/src-tauri/Cargo.toml b/samples/Xpress.Engine.Desktop/app/src-tauri/Cargo.toml
index 1636be8..b0c9cfa 100644
--- a/samples/Xpress.Engine.Desktop/app/src-tauri/Cargo.toml
+++ b/samples/Xpress.Engine.Desktop/app/src-tauri/Cargo.toml
@@ -21,5 +21,5 @@ tauri-build = { version = "2.8.0", features = [] }
 serde_json = "1.0"
 serde = { version = "1.0", features = ["derive"] }
 log = "0.4"
-tauri = { version = "2.13.0", features = [] }
+tauri = { version = "2.13.0", features = ["macos-private-api"] }
 tauri-plugin-log = "2"
diff --git a/samples/Xpress.Engine.Desktop/app/src-tauri/tauri.conf.json b/samples/Xpress.Engine.Desktop/app/src-tauri/tauri.conf.json
index 02c4a14..ace4565 100644
--- a/samples/Xpress.Engine.Desktop/app/src-tauri/tauri.conf.json
+++ b/samples/Xpress.Engine.Desktop/app/src-tauri/tauri.conf.json
@@ -21,9 +21,15 @@
         "fullscreen": false,
         "dragDropEnabled": true,
         "center": true,
-        "visible": false
+        "visible": false,
+        "transparent": true,
+        "windowEffects": {
+          "effects": ["hudWindow"],
+          "state": "active"
+        }
       }
     ],
+    "macOSPrivateApi": true,
     "security": {
       "csp": null
     }
diff --git a/samples/Xpress.Engine.Desktop/app/src/icons.tsx b/samples/Xpress.Engine.Desktop/app/src/icons.tsx
index 501258b..d4a00d9 100644
--- a/samples/Xpress.Engine.Desktop/app/src/icons.tsx
+++ b/samples/Xpress.Engine.Desktop/app/src/icons.tsx
@@ -58,6 +58,7 @@ const paths = {
   save: <><path d="M5 3h11l3 3v13a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2z" /><path d="M8 3v5h7V3M8 21v-6h8v6" /></>,
   trash: <><path d="M4 7h16M10 11v6M14 11v6" /><path d="M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3" /></>,
   chart: <path d="M4 20V10M10 20V4M16 20v-7M22 20H2" />,
+  glass: <><rect x="4" y="4" width="16" height="16" rx="3" /><path d="M8 13l5-5M10 17l7-7" /></>,
   theme: <><circle cx="12" cy="12" r="8" /><path d="M12 4a8 8 0 0 1 0 16z" fill="currentColor" /></>,
   send: <><path d="M21 3L3 10.5l7 2.5 2.5 7z" /><path d="M10 13l5-5" /></>,
   files: <><path d="M15 3H8a2 2 0 0 0-2 2v11a2 2 0 0 0 2 2h8a2 2 0 0 0 2-2V6z" /><path d="M15 3v3h3M3 8v11a2 2 0 0 0 2 2h9" /></>,
diff --git a/samples/Xpress.Engine.Desktop/app/src/index.css b/samples/Xpress.Engine.Desktop/app/src/index.css
index d554766..8787366 100644
--- a/samples/Xpress.Engine.Desktop/app/src/index.css
+++ b/samples/Xpress.Engine.Desktop/app/src/index.css
@@ -557,3 +557,12 @@ button.folder:hover{border-color:var(--accent)}
 .deltag .stopdel{width:18px;height:18px;border-radius:4px}
 .efoot .deleting .stopdel{width:22px;height:22px}
 .stopdel:hover{background:color-mix(in srgb,var(--bad) 14%,transparent)}
+
+/* Cristal: en la app de macOS la ventana es transparente con la vibración del sistema detrás
+   (windowEffects en tauri.conf.json); el fondo de la página deja pasar parte de ella. En el
+   navegador y en los demás sistemas, el fondo opaco de siempre. */
+/* Las opacidades salen de Configuración › General › Transparencia (applyGlass en theme.ts). */
+:root.glass{--glass:color-mix(in srgb,var(--win) var(--glass-page,40%),transparent);--glass-side:color-mix(in srgb,var(--side) var(--glass-side-page,25%),transparent)}
+:root.glass body{background:var(--glass)}
+:root.glass .rail,:root.glass .actions{background:var(--glass-side)}
+:root.glass .lhead,:root.glass .clist th,:root.glass .etable th,:root.glass .tabs{background:var(--glass);-webkit-backdrop-filter:blur(20px);backdrop-filter:blur(20px)}
diff --git a/samples/Xpress.Engine.Desktop/app/src/main.tsx b/samples/Xpress.Engine.Desktop/app/src/main.tsx
index a384e65..4a23355 100644
--- a/samples/Xpress.Engine.Desktop/app/src/main.tsx
+++ b/samples/Xpress.Engine.Desktop/app/src/main.tsx
@@ -2,9 +2,10 @@ import { StrictMode } from 'react'
 import { createRoot } from 'react-dom/client'
 import './index.css'
 import App from './App.tsx'
-import { applyTheme, savedTheme } from './theme'
+import { applyGlass, applyTheme, savedGlass, savedTheme } from './theme'
 
 applyTheme(savedTheme())
+applyGlass(savedGlass())
 
 createRoot(document.getElementById('root')!).render(
   <StrictMode>
diff --git a/samples/Xpress.Engine.Desktop/app/src/theme.ts b/samples/Xpress.Engine.Desktop/app/src/theme.ts
index df3e172..0960af4 100644
--- a/samples/Xpress.Engine.Desktop/app/src/theme.ts
+++ b/samples/Xpress.Engine.Desktop/app/src/theme.ts
@@ -21,3 +21,43 @@ export function setTheme(theme: Theme) {
   else localStorage.setItem('theme', theme);
   applyTheme(theme);
 }
+
+/**
+ * Transparencia de la ventana (solo la app de macOS: ventana con vibración detrás). Cada nivel es
+ * la opacidad del fondo de la página y de los laterales (riel y barra de acciones); «off», opaco.
+ * Se guarda en este equipo, como el tema.
+ */
+export type Glass = 'off' | 'low' | 'medium' | 'high';
+
+const glassLevels: Record<Exclude<Glass, 'off'>, { page: number; side: number }> = {
+  low: { page: 70, side: 50 },
+  medium: { page: 40, side: 25 },
+  high: { page: 20, side: 10 },
+};
+
+/** ¿Puede esta ventana ser transparente? Solo en la app de macOS. */
+export const glassAvailable = navigator.userAgent.includes('Mac') && '__TAURI_INTERNALS__' in window;
+
+export function savedGlass(): Glass {
+  const g = localStorage.getItem('glass');
+  return g === 'off' || g === 'low' || g === 'high' ? g : 'medium';
+}
+
+/** Pinta la transparencia elegida: la clase `glass` y sus dos opacidades en variables CSS. */
+export function applyGlass(glass: Glass) {
+  const root = document.documentElement;
+  if (!glassAvailable || glass === 'off') {
+    root.classList.remove('glass');
+    return;
+  }
+  const level = glassLevels[glass];
+  root.style.setProperty('--glass-page', `${level.page}%`);
+  root.style.setProperty('--glass-side-page', `${level.side}%`);
+  root.classList.add('glass');
+}
+
+export function setGlass(glass: Glass) {
+  if (glass === 'medium') localStorage.removeItem('glass');
+  else localStorage.setItem('glass', glass);
+  applyGlass(glass);
+}
diff --git a/samples/Xpress.Engine.Desktop/app/src/views/ConfigView.tsx b/samples/Xpress.Engine.Desktop/app/src/views/ConfigView.tsx
index 7f78f5d..774f23e 100644
--- a/samples/Xpress.Engine.Desktop/app/src/views/ConfigView.tsx
+++ b/samples/Xpress.Engine.Desktop/app/src/views/ConfigView.tsx
@@ -5,7 +5,7 @@ import { Dropdown } from '../Dropdown';
 import { Icon, type IconName } from '../icons';
 import { structureCategories, structureOf, structures } from '../model';
 import { isLinux } from '../platform';
-import { savedTheme, setTheme, type Theme } from '../theme';
+import { glassAvailable, savedGlass, savedTheme, setGlass, setTheme, type Glass, type Theme } from '../theme';
 import { TelegramTab } from './TelegramTab';
 
 type BoolKey = 'unbufferedInternal' | 'unbufferedNetwork' | 'unbufferedExternal' | 'unbufferedMemory';
@@ -495,6 +495,13 @@ const themes: { value: Theme; label: string; hint: string }[] = [
   { value: 'dark', label: 'Oscuro', hint: 'Siempre oscuro' },
 ];
 
+const glasses: { value: Glass; label: string; hint: string }[] = [
+  { value: 'off', label: 'Ninguna', hint: 'Ventana opaca' },
+  { value: 'low', label: 'Poca', hint: 'Se intuye lo que hay detrás de la ventana' },
+  { value: 'medium', label: 'Media', hint: 'Se ve el escritorio difuminado detrás de la ventana' },
+  { value: 'high', label: 'Mucha', hint: 'Casi todo cristal: el escritorio se ve claro detrás' },
+];
+
 type SwitchKey = 'copyEmptyFiles' | 'verifySize' | 'autoRequeueNoRoom' | 'watchFolders' | 'recordOutsideDeletes' | 'recordOutsideCopies' | 'autoMount';
 
 /** Una fila de General: icono, nombre, una línea de pista y su control. */
@@ -510,6 +517,8 @@ function Row({ icon, label, hint, children }: { icon: IconName; label: string; h
 
 function GeneralTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
   const [theme, chooseTheme] = useState<Theme>(savedTheme);
+  const [glass, chooseGlass] = useState<Glass>(savedGlass);
+  const glassInfo = glasses.find(g => g.value === glass) ?? glasses[2];
   const themeInfo = themes.find(t => t.value === theme) ?? themes[0];
   const removal = moveRemovals.find(m => m.value === settings.moveRemoval) ?? moveRemovals[0];
   const toggle = (key: SwitchKey, label: string) => (
@@ -526,6 +535,12 @@ function GeneralTab({ settings, onSave }: { settings: AppSettings; onSave: (chan
           <Dropdown label="Tema" value={theme} onChange={v => { chooseTheme(v as Theme); setTheme(v as Theme); }}
             options={themes.map(t => ({ value: t.value, label: t.label }))} />
         </Row>
+        {glassAvailable && (
+          <Row icon="glass" label="Transparencia" hint={glassInfo.hint}>
+            <Dropdown label="Transparencia" value={glass} onChange={v => { chooseGlass(v as Glass); setGlass(v as Glass); }}
+              options={glasses.map(g => ({ value: g.value, label: g.label }))} />
+          </Row>
+        )}
         <Row icon="modeMove" label="Al mover, el origen" hint={removal.hint}>
           <Dropdown label="Al mover, el origen" value={removal.value} onChange={v => onSave({ moveRemoval: v as MoveRemoval })}
             options={moveRemovals.map(m => ({ value: m.value, label: m.label }))} />
```
