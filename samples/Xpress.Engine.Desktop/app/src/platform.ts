/** Lo que cambia según el sistema: el nombre de su explorador de archivos. */
export const isWindows = navigator.userAgent.includes('Windows');
export const systemExplorer = isWindows ? 'el Explorador' : 'el Finder';
export const revealTip = `Abrir en ${systemExplorer}`;
