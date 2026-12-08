/** Tema de la app: el del sistema (por defecto), claro u oscuro. Se guarda en este equipo. */
export type Theme = 'system' | 'light' | 'dark';

export function savedTheme(): Theme {
  const t = localStorage.getItem('theme');
  return t === 'light' || t === 'dark' ? t : 'system';
}

/** Pinta la app con el tema y lo pasa a la ventana (barra de título); «system» vuelve al del sistema. */
export function applyTheme(theme: Theme) {
  if (theme === 'system') document.documentElement.removeAttribute('data-theme');
  else document.documentElement.dataset.theme = theme;
  if (!('__TAURI_INTERNALS__' in window)) return;
  import('@tauri-apps/api/window')
    .then(({ getCurrentWindow }) => getCurrentWindow().setTheme(theme === 'system' ? null : theme))
    .catch(e => console.warn('No se pudo cambiar el tema de la ventana', e));
}

export function setTheme(theme: Theme) {
  if (theme === 'system') localStorage.removeItem('theme');
  else localStorage.setItem('theme', theme);
  applyTheme(theme);
}
