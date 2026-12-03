import { formatBytes, type DeviceKind, type StructureMode, type TargetState, type TargetView } from './api';
import type { IconName } from './icons';

export const stateLabel: Record<TargetState, string> = {
  copy: 'Copiando', off: 'Desconectado', done: 'Terminado', paused: 'En pausa', queued: 'En cola', idle: 'Libre',
  cancelled: 'Cancelado',
};

export const stateColor: Record<TargetState, string> = {
  copy: 'var(--accent)', off: 'var(--bad)', done: 'var(--ok)', paused: 'var(--warn)', queued: 'var(--info)', idle: 'var(--mute)',
  cancelled: 'var(--mute)',
};

/** Contadores de arriba (como el Converter): siempre en el mismo sitio, aunque estén a 0. */
export const counters: { state: TargetState; icon: IconName }[] = [
  { state: 'copy', icon: 'copying' },
  { state: 'queued', icon: 'clock' },
  { state: 'paused', icon: 'pause' },
  { state: 'off', icon: 'unplug' },
  { state: 'done', icon: 'check' },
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
 * Filtro múltiple como el del Copier: dentro de un grupo vale cualquiera de los marcados;
 * entre grupos (tipo y estado) tienen que cumplirse los dos. Nada marcado = todos.
 */
export interface DeviceFilter { kinds: DeviceKind[]; states: TargetState[]; readers?: boolean }
export const noFilter: DeviceFilter = { kinds: [], states: [], readers: false };
/** «Lectores» va con los estados (como el READER del Copier): cualquiera de los marcados vale. */
export const matches = (t: TargetView, f: DeviceFilter, reading: ReadonlySet<number> = new Set()) =>
  (f.kinds.length === 0 || (t.device != null && f.kinds.includes(t.device.kind)))
  && ((f.states.length === 0 && !f.readers) || f.states.includes(t.state) || (!!f.readers && reading.has(t.id)));

/** Lo que pasa ahora en el destino, en una línea corta. */
export function nowText(t: TargetView): string {
  if (t.state === 'off') return 'Desconectado: su trabajo espera';
  if (t.state === 'paused') return 'En pausa';
  if (t.now.length > 0) return t.now.map(n => n.name).join(', ');
  if (t.state === 'queued') {
    const n = t.filesTotal - t.filesDone + t.filesRecopying;
    return `En cola: ${n} ${n === 1 ? 'fichero' : 'ficheros'}`;
  }
  if (t.state === 'cancelled') {
    const n = t.filesCancelledRecent;
    return `Cancelado · ${n} ${n === 1 ? 'fichero cancelado' : 'ficheros cancelados'}${t.filesDone ? ` · ${t.filesDone} copiados` : ''}`;
  }
  if (t.state === 'done') {
    const extra = [
      t.filesSkipped && `${t.filesSkipped} ya estaban`,
      t.filesRecopied && `${t.filesRecopied} recopiados`,
      t.filesFailed && `${t.filesFailed} fallaron`,
    ].filter(Boolean);
    return extra.join(' · ');   // terminado sin novedades: nada (el color ya lo dice)
  }
  return '';
}

/** Lo que cada vista necesita para pintar y para que la selección, el menú y el arrastre funcionen igual en todas. */
export interface ViewProps {
  targets: TargetView[];
  selection: number[];
  dropIds?: number[];
  onSelect: (id: number, e: React.MouseEvent | React.KeyboardEvent) => void;
  onMenu: (id: number, e: React.MouseEvent) => void;
  onOpen: (id: number) => void;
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
    onDoubleClick: () => p.onOpen(t.id),
    onContextMenu: (e: React.MouseEvent) => p.onMenu(t.id, e),
    onKeyDown: (e: React.KeyboardEvent) => {
      if (e.key === 'Enter') p.onOpen(t.id);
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
    t.bytesTotal > 0 ? `${formatBytes(t.bytesDone)} de ${formatBytes(t.bytesTotal)} · ${t.filesDone} de ${t.filesTotal} ficheros` : '',
    t.filesSkipped ? `${t.filesSkipped} ya estaban` : '',
    t.filesRecopying ? `Recopiando ${t.filesRecopying} (no cuentan)` : '',
    t.filesRecopied ? `${t.filesRecopied} recopiados (no cuentan)` : '',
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
  { key: 'diskStructure', icon: 'disk', label: 'Discos y red' },
  { key: 'memoryStructure', icon: 'usb', label: 'Memorias' },
  { key: 'cellStructure', icon: 'phone', label: 'Celulares' },
] as const;
export type StructureKey = typeof structureCategories[number]['key'];

/** Categoría de estructura de un tipo de dispositivo (como IsDisk/IsMemory/IsCell del Copier). */
export const categoryOf = (kind?: DeviceKind) =>
  structureCategories.find(c => c.key === (kind === 'memory' ? 'memoryStructure' : kind === 'cell' ? 'cellStructure' : 'diskStructure'))!;
