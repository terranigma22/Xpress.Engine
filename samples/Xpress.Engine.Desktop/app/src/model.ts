import { formatBytes, type DeviceKind, type StructureMode, type TargetState, type TargetView } from './api';
import type { IconName } from './icons';

export const stateLabel: Record<TargetState, string> = {
  copy: 'Copiando', off: 'Desconectado', done: 'Terminado', errors: 'Con errores', paused: 'En pausa', queued: 'En cola', idle: 'Libre',
  cancelled: 'Cancelado',
};

export const stateColor: Record<TargetState, string> = {
  copy: 'var(--accent)', off: 'var(--bad)', done: 'var(--ok)', errors: 'var(--bad)', paused: 'var(--warn)', queued: 'var(--info)', idle: 'var(--mute)',
  cancelled: 'var(--mute)',
};

/** Contadores de arriba (como el Converter): siempre en el mismo sitio, aunque estén a 0. */
export const counters: { state: TargetState; icon: IconName }[] = [
  { state: 'copy', icon: 'copying' },
  { state: 'queued', icon: 'clock' },
  { state: 'paused', icon: 'pause' },
  { state: 'off', icon: 'unplug' },
  { state: 'done', icon: 'check' },
  { state: 'errors', icon: 'alert' },
  { state: 'cancelled', icon: 'x' },
];

export type ViewKind = 'detailed' | 'compact';

/** Solo el dispositivo: la carpeta de trabajo es la misma en todos y se ve en el detalle. */
export const deviceName = (t: TargetView) => t.alias || t.name.split(' · ')[0];

export const kinds: { kind: DeviceKind; icon: IconName; label: string }[] = [
  { kind: 'boot', icon: 'boot', label: 'Discos de arranque' },
  { kind: 'hdd', icon: 'hdd', label: 'Discos internos' },
  { kind: 'external', icon: 'disk', label: 'Discos externos' },
  { kind: 'memory', icon: 'usb', label: 'Memorias' },
  { kind: 'cell', icon: 'phone', label: 'Celulares y tablets' },
  { kind: 'network', icon: 'net', label: 'Red' },
];
const kindSingular: Record<DeviceKind, string> = {
  boot: 'Disco de arranque', hdd: 'Disco interno', external: 'Disco externo', memory: 'Memoria', cell: 'Celular', network: 'Red',
};
export const kindName = (k: DeviceKind) => kindSingular[k];

/** «Disco interno · SATA · NTFS», y si el tipo se cambió a mano, cuál se había detectado. */
export const deviceDescription = (d: { kind: DeviceKind; detectedKind: DeviceKind; bus: string; format: string }) =>
  [kindName(d.kind) + (d.kind !== d.detectedKind ? ` (detectado: ${kindName(d.detectedKind).toLowerCase()})` : ''), d.bus, d.format]
    .filter(Boolean).join(' · ');

export const kindIcon = (k: DeviceKind): IconName => kinds.find(x => x.kind === k)?.icon ?? 'disk';
export const kindLabel = (k: DeviceKind) => kinds.find(x => x.kind === k)?.label ?? '';

export const deviceIcon = (t: TargetView): IconName =>
  t.device ? kindIcon(t.device.kind) : t.mode === 'isolated' ? 'usb' : 'disk';

/**
 * Filtro múltiple como el del Copier (MatchFilter): se ve lo que cumpla CUALQUIERA de lo marcado
 * (tipos, estados, Lectores, Escritores). Nada marcado = todos.
 */
export interface DeviceFilter { kinds: DeviceKind[]; states: TargetState[]; readers?: boolean; writers?: boolean }
export const noFilter: DeviceFilter = { kinds: [], states: [], readers: false, writers: false };
export const isEmptyFilter = (f: DeviceFilter) => f.kinds.length === 0 && f.states.length === 0 && !f.readers && !f.writers;
/** Escritor, como el Writting del Copier: tiene trabajo sin terminar. */
export const isWriter = (t: TargetView) => t.filesDone + t.filesFailed + t.filesSkipped < t.filesTotal;
export const matches = (t: TargetView, f: DeviceFilter, reading: ReadonlySet<number> = new Set()) =>
  isEmptyFilter(f)
  || (t.device != null && f.kinds.includes(t.device.kind))
  || f.states.includes(t.state)
  || (!!f.readers && reading.has(t.id))
  || (!!f.writers && isWriter(t));

/**
 * Lo que se ve avanzar, igual que la barra. Una recopia (un fichero ya entregado que se vuelve a
 * tirar, por ejemplo porque se borró en el dispositivo) vuelve a contar como por copiar: copiar 6,
 * borrarlos y volver a tirarlos va de 0/6 a 6/6, como la primera vez.
 */
export const shownBytes = (t: TargetView) =>
  t.progressTotal > 0 ? { done: t.progressDone, total: t.progressTotal } : { done: t.bytesDone, total: t.bytesTotal };
export const shownFiles = (t: TargetView) =>
  ({ done: Math.max(0, t.filesDone - t.filesRecopying), total: t.filesTotal });

/**
 * Tooltips de un destino: tabla «Etiqueta\tValor» con un título, como los de la memoria. Solo
 * aparecen las filas que dicen algo (nada de «0 con error»).
 */
const table = (title: string, rows: [string, string | number | false | null | undefined][]) =>
  [title, ...rows.filter(([, v]) => v !== false && v != null && v !== '' && v !== 0).map(([k, v]) => `${k}\t${v}`)].join('\n');

/** Ficheros y tamaño: lo que hay en el dispositivo y lo que pasó en la sesión. */
export const deliveredTip = (t: TargetView) => table('En el dispositivo', [
  ['Ficheros', `${t.filesDone} de ${t.filesTotal}`],
  ['Tamaño', `${formatBytes(t.bytesDone)} de ${formatBytes(t.bytesTotal)}`],
  ['Reemplazando (no cuentan de nuevo)', t.filesRecopying],
  ['Recopiados', t.filesRecopied],
  ['Ya estaban', t.filesSkipped],
  ['Con error', t.filesFailed],
  ['Cancelados', t.filesCancelled],
]);

/**
 * El libre que se enseña: mientras le queda trabajo, el que tendrá al terminar (lo que importa para
 * saber cuánto margen queda); sin trabajo, el real.
 */
export function shownFree(t: TargetView): { bytes: number; after: boolean } | null {
  if (t.bytesRemaining > 0 && t.freeAfter != null) return { bytes: Math.max(0, t.freeAfter), after: true };
  const free = targetFree(t);
  return free != null ? { bytes: free, after: false } : null;
}

/**
 * El libre de ahora de un destino: el que mide el engine (con el disco quieto, sin bailar mientras
 * copia); si aún no lo sabe, el que da el sistema.
 */
export const targetFree = (t: TargetView): number | null => t.freeBytes ?? t.device?.freeBytes ?? null;

/** Espacio de un destino, con el libre del engine. */
export const targetSpace = (t: TargetView) => t.device ? { freeBytes: targetFree(t) ?? t.device.freeBytes, totalBytes: t.device.totalBytes } : null;

/** Espacio del dispositivo. */
export const spaceTip = (d: { freeBytes: number; totalBytes: number }) => table('Espacio', [
  ['Ocupado', formatBytes(d.totalBytes - d.freeBytes)],
  ['Libre', formatBytes(d.freeBytes)],
  ['Total', formatBytes(d.totalBytes)],
]);

/** RAM del destino: lo leído que espera a escribirse aquí. */
export const ramTip = (t: TargetView) => table('RAM del destino', [
  ['Esperando a escribirse', formatBytes(t.ramInUse)],
  ['Tope', formatBytes(t.ramLimit)],
  ['Estado', t.ramLimit > 0 && t.ramInUse >= 0.95 * t.ramLimit && 'Lleno: el destino es el lento'],
]);

/** Lo que pasa ahora en el destino, en una línea corta. */
export function nowText(t: TargetView): string {
  if (t.state === 'off') return 'Desconectado: su trabajo espera';
  if (t.state === 'paused') return 'En pausa';
  if (t.current) return t.current.name;
  if (t.state === 'queued') {
    const n = t.filesTotal - t.filesDone + t.filesRecopying;
    return `En cola: ${n} ${n === 1 ? 'fichero' : 'ficheros'}`;
  }
  if (t.state === 'cancelled') {
    const n = t.filesCancelledRecent;
    return `Cancelado · ${n} ${n === 1 ? 'fichero cancelado' : 'ficheros cancelados'}${t.filesDone ? ` · ${t.filesDone} copiados` : ''}`;
  }
  if (t.state === 'errors') return `${t.filesFailed} ${t.filesFailed === 1 ? 'fichero sin copiar' : 'ficheros sin copiar'}`;
  return '';
}

/** Lo que cada vista necesita para pintar y para que la selección, el menú y el arrastre funcionen igual en todas. */
export interface ViewProps {
  targets: TargetView[];
  selection: number[];
  dropIds?: number[];
  onSelect: (id: number, e: React.MouseEvent | React.KeyboardEvent) => void;
  onMenu: (id: number, e: React.MouseEvent) => void;
  /** Doble clic o Enter: el explorador interno. */
  onExplore: (id: number) => void;
  /** Clic en el icono: la carpeta en el Finder / Explorador. */
  onReveal: (id: number) => void;
  /** La estructura que se aplicará a ese destino (según su categoría). */
  structureFor?: (t: TargetView) => { icon: IconName; label: string; category: string } | undefined;
}

/** Atributos comunes de una fila o ficha: data-id lo usa el arrastre para saber qué hay bajo el ratón. */
export function itemProps(t: TargetView, p: ViewProps) {
  return {
    'data-id': t.id,
    tabIndex: 0,
    'aria-selected': p.selection.includes(t.id),
    onClick: (e: React.MouseEvent) => p.onSelect(t.id, e),
    onDoubleClick: () => p.onExplore(t.id),
    onContextMenu: (e: React.MouseEvent) => p.onMenu(t.id, e),
    onKeyDown: (e: React.KeyboardEvent) => {
      if (e.key === 'Enter') p.onExplore(t.id);
      if (e.key === ' ') { e.preventDefault(); p.onSelect(t.id, e); }
    },
  };
}

export const itemClass = (t: TargetView, p: ViewProps, base: string) =>
  `${base}${p.selection.includes(t.id) ? ' sel' : ''}${p.dropIds?.includes(t.id) ? ' drop' : ''}`;

/** Lo que antes era el detalle: va en el tooltip del nombre (una línea por dato). */
export function deviceTip(t: TargetView): string {
  return [
    table(deviceName(t), [
      ['Dispositivo', t.alias ? t.deviceName : undefined],
      ['Estado', stateLabel[t.state]],
      ['Tipo', t.device && (kindName(t.device.kind) + (t.device.kind !== t.device.detectedKind ? ` (detectado: ${kindName(t.device.detectedKind).toLowerCase()})` : ''))],
      ['Conexión', t.device?.bus],
      ['Formato', t.device?.format],
      ['Libre', t.device && t.device.totalBytes > 0 && `${formatBytes(targetFree(t) ?? t.device.freeBytes)} de ${formatBytes(t.device.totalBytes)}`],
      ['Libre al terminar', shownFree(t)?.after && formatBytes(shownFree(t)!.bytes)],
      ['Lectura', t.mode === 'shared' ? 'Compartida' : 'Aislada'],
      ['Escritura', t.unbuffered ? 'Sin búfer' : 'Con búfer'],
      ['Prioridad', t.priority],
      ['Ruta', t.root],
    ]),
    t.bytesTotal > 0 || t.filesTotal > 0 ? deliveredTip(t) : '',
    'Doble clic: abrir la carpeta',
  ].filter(Boolean).join('\n');
}

/** Modos de estructura, en el orden del Copier (clic avanza, clic derecho retrocede). */
export const structures: { mode: StructureMode; icon: IconName; label: string; hint: string }[] = [
  { mode: 'preserve', icon: 'tree', label: 'Estructura', hint: 'El camino completo desde la raíz del disco de origen' },
  { mode: 'keepFolder', icon: 'folder', label: 'Carpetas', hint: 'Lo que tiras con su organización; un fichero suelto conserva su carpeta' },
  { mode: 'onlyFiles', icon: 'file', label: 'Ficheros', hint: 'Todo suelto en la raíz' },
  { mode: 'customFolder', icon: 'folderStar', label: 'Carpeta personalizada', hint: 'Como Carpetas, dentro de una carpeta con nombre propio' },
  { mode: 'noStructure', icon: 'files', label: 'Sin estructura', hint: 'Carpeta: como Carpetas · fichero: suelto en la raíz' },
  { mode: 'topFolder', icon: 'folderUp', label: 'Carpeta superior', hint: 'Como Carpetas, con la carpeta de encima' },
];
export const structureOf = (m: StructureMode) => structures.find(s => s.mode === m) ?? structures[0];

/** Categorías de estructura, como el Copier: cada una con su modo. */
export const structureCategories = [
  { key: 'diskStructure', explorerKey: 'explorerStructureDisk', icon: 'disk', label: 'Discos y red' },
  { key: 'memoryStructure', explorerKey: 'explorerStructureMemory', icon: 'usb', label: 'Memorias' },
  { key: 'cellStructure', explorerKey: 'explorerStructureCell', icon: 'phone', label: 'Celulares y tablets' },
] as const;
export type StructureKey = typeof structureCategories[number]['key'];

/** Categoría de estructura de un tipo de dispositivo (como IsDisk/IsMemory/IsCell del Copier). */
export const categoryOf = (kind?: DeviceKind) =>
  structureCategories.find(c => c.key === (kind === 'memory' ? 'memoryStructure' : kind === 'cell' ? 'cellStructure' : 'diskStructure'))!;

/** Cómo se ordenan los destinos. «Manual»: el que deja el usuario arrastrándolos. */
export type SortKey = 'arrival' | 'manual' | 'name' | 'kind' | 'free' | 'capacity' | 'priority';
export interface DeviceSort { key: SortKey; desc: boolean }
export const defaultSort: DeviceSort = { key: 'arrival', desc: false };

export const sortKeys: { key: SortKey; icon: IconName; label: string; directed: boolean }[] = [
  { key: 'arrival', icon: 'clock', label: 'Llegada', directed: true },
  { key: 'manual', icon: 'grip', label: 'Manual', directed: false },
  { key: 'name', icon: 'edit', label: 'Nombre', directed: true },
  { key: 'kind', icon: 'devices', label: 'Tipo', directed: true },
  { key: 'free', icon: 'chart', label: 'Espacio libre', directed: true },
  { key: 'capacity', icon: 'hdd', label: 'Capacidad', directed: true },
  { key: 'priority', icon: 'up', label: 'Prioridad', directed: true },
];

/** Lo que identifica un dispositivo entre conexiones (el número de destino cambia). */
export const orderKey = (t: TargetView) => t.device?.id ?? t.root;

const kindRank = (t: TargetView) => {
  const i = kinds.findIndex(k => k.kind === t.device?.kind);
  return i < 0 ? kinds.length : i;
};

/**
 * Ordena los destinos. Empates (y los que no están en el orden manual): por llegada.
 * Manual: según la lista guardada; los nuevos van al final.
 */
export function sortTargets(list: TargetView[], sort: DeviceSort, manual: readonly string[]): TargetView[] {
  const byArrival = (a: TargetView, b: TargetView) => a.id - b.id;
  if (sort.key === 'manual') {
    const pos = new Map(manual.map((k, i) => [k, i]));
    const at = (t: TargetView) => pos.get(orderKey(t)) ?? Number.MAX_SAFE_INTEGER;
    return [...list].sort((a, b) => at(a) - at(b) || byArrival(a, b));
  }
  const name = new Intl.Collator('es', { numeric: true, sensitivity: 'base' });
  const compare: (a: TargetView, b: TargetView) => number = {
    arrival: byArrival,
    manual: byArrival,
    name: (a: TargetView, b: TargetView) => name.compare(deviceName(a), deviceName(b)),
    kind: (a: TargetView, b: TargetView) => kindRank(a) - kindRank(b),
    free: (a: TargetView, b: TargetView) => (shownFree(a)?.bytes ?? 0) - (shownFree(b)?.bytes ?? 0),
    capacity: (a: TargetView, b: TargetView) => (a.device?.totalBytes ?? 0) - (b.device?.totalBytes ?? 0),
    // De más a menos prioridad: lo natural es ver arriba lo que va primero.
    priority: (a: TargetView, b: TargetView) => b.priority - a.priority,
  }[sort.key];
  const sign = sort.desc ? -1 : 1;
  return [...list].sort((a, b) => sign * compare(a, b) || byArrival(a, b));
}

/**
 * Mueve `moving` antes (o después) de `to` en el orden manual. `all` es el orden que se ve ahora con
 * todos los destinos (también los que oculta el filtro); devuelve la lista nueva de claves.
 */
export function moveInOrder(all: readonly string[], moving: readonly string[], to: string, after: boolean): string[] {
  if (moving.includes(to)) return [...all];
  const rest = all.filter(k => !moving.includes(k));
  const at = rest.indexOf(to) + (after ? 1 : 0);
  const block = all.filter(k => moving.includes(k));
  return [...rest.slice(0, at), ...block, ...rest.slice(at)];
}

/** Un disco de otro equipo de la red: su id es agent:<id del equipo>|<id allí>. */
export const isRemote = (d: { id: string }) => d.id.startsWith('agent:');
