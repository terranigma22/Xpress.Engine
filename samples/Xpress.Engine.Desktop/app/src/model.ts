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

export type ViewKind = 'detailed' | 'compact' | 'tiles';

/** Solo el dispositivo: la carpeta de trabajo es la misma en todos y se ve en el detalle. */
export const deviceName = (t: TargetView) => t.name.split(' · ')[0];

export const kinds: { kind: DeviceKind; icon: IconName; label: string }[] = [
  { kind: 'boot', icon: 'boot', label: 'Discos de arranque' },
  { kind: 'hdd', icon: 'hdd', label: 'Discos internos' },
  { kind: 'external', icon: 'disk', label: 'Discos externos' },
  { kind: 'memory', icon: 'usb', label: 'Memorias' },
  { kind: 'cell', icon: 'phone', label: 'Celulares' },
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

/** Mientras se recopia, lo entregado (lo que cuenta) no baja: se explica en el tooltip. */
export function deliveredTip(t: TargetView): string | undefined {
  if (t.filesRecopying === 0) return undefined;
  return `Se vuelven a copiar ${t.filesRecopying} ${t.filesRecopying === 1 ? 'fichero ya entregado' : 'ficheros ya entregados'}: no cuentan de nuevo\n`
    + `Entregado: ${formatBytes(t.bytesDone)} de ${formatBytes(t.bytesTotal)} · ${t.filesDone} de ${t.filesTotal} ficheros`;
}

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
  const lines = [
    [stateLabel[t.state], t.device ? kindLabel(t.device.kind).toLowerCase() : '', t.mode === 'shared' ? 'compartido' : 'aislado',
      t.unbuffered ? 'sin búfer' : 'con búfer'].filter(Boolean).join(' · '),
    t.bytesTotal > 0 ? `Entregado: ${formatBytes(t.bytesDone)} de ${formatBytes(t.bytesTotal)} · ${t.filesDone} de ${t.filesTotal} ficheros` : '',
    t.filesRecopied || t.filesRecopying ? `Recopias: ${t.filesRecopied} hechas${t.filesRecopying ? `, ${t.filesRecopying} pendientes` : ''}` : '',
    t.filesSkipped ? `${t.filesSkipped} ya estaban` : '',
    t.filesFailed ? `${t.filesFailed} fallaron` : '',
    t.filesCancelled ? `${t.filesCancelled} cancelados en la sesión` : '',
    t.priority ? `Prioridad ${t.priority}` : '',
    t.root,
    'Doble clic: abrir la carpeta',
  ];
  return lines.filter(Boolean).join('\n');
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
  { key: 'cellStructure', explorerKey: 'explorerStructureCell', icon: 'phone', label: 'Celulares' },
] as const;
export type StructureKey = typeof structureCategories[number]['key'];

/** Categoría de estructura de un tipo de dispositivo (como IsDisk/IsMemory/IsCell del Copier). */
export const categoryOf = (kind?: DeviceKind) =>
  structureCategories.find(c => c.key === (kind === 'memory' ? 'memoryStructure' : kind === 'cell' ? 'cellStructure' : 'diskStructure'))!;
