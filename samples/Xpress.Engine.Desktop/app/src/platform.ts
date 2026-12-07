/** Lo que cambia según el sistema: el nombre de su explorador de archivos. */
export const isWindows = navigator.userAgent.includes('Windows');
export const isMac = navigator.userAgent.includes('Mac');
export const systemExplorer = isWindows ? 'el Explorador' : 'el Finder';
export const revealTip = `Abrir en ${systemExplorer}`;

/** Las teclas modificadoras pulsadas ahora, y el botón derecho del ratón (arrastrar con él). */
export interface Keys { ctrl: boolean; alt: boolean; shift: boolean; meta: boolean; right: boolean }
const noKeys: Keys = { ctrl: false, alt: false, shift: false, meta: false, right: false };

/**
 * Las teclas pulsadas ahora mismo, preguntadas al sistema (comando `modifiers` de la app). Al soltar
 * algo arrastrado desde el Finder o el Explorador la ventana no tiene el foco y la página no ve las teclas.
 * Fuera de la app (en el navegador) no hay a quién preguntar: ninguna.
 */
export async function modifiersNow(): Promise<Keys> {
  if (!('__TAURI_INTERNALS__' in window)) return noKeys;
  try {
    const { invoke } = await import('@tauri-apps/api/core');
    return await invoke<Keys>('modifiers');
  } catch (e) {
    console.warn('No se pudieron leer las teclas pulsadas', e);
    return noKeys;
  }
}
