// Cliente de la API local del engine (proceso .NET en 127.0.0.1:5199).
const BASE = 'http://127.0.0.1:5199/api';

/** Tipo de dispositivo, como en el Copier (lo decide la app, no el engine). */
export type DeviceKind = 'boot' | 'hdd' | 'external' | 'memory' | 'cell' | 'network';

/** Modos de estructura, los del Copier. */
export type StructureMode = 'preserve' | 'keepFolder' | 'onlyFiles' | 'customFolder' | 'noStructure' | 'topFolder';

export interface AppSettings {
  diskStructure: StructureMode;
  memoryStructure: StructureMode;
  cellStructure: StructureMode;
  customFolder: string;
  addDateToCustomFolder: boolean;
  /** La carpeta personalizada tal como se usará hoy (con la fecha si está activada). */
  customFolderToday?: string;
  /** Escritura sin búfer por tipo de dispositivo. */
  unbufferedInternal: boolean;
  unbufferedNetwork: boolean;
  unbufferedExternal: boolean;
  unbufferedMemory: boolean;
  limitRam: boolean;
}

export type TargetState = 'copy' | 'off' | 'paused' | 'queued' | 'done' | 'idle' | 'cancelled';

export interface Device {
  name: string;
  root: string;
  totalBytes: number;
  freeBytes: number;
  format: string;
  isSystem: boolean;
  kind: DeviceKind;
  targetId?: number;
}

export interface TargetView {
  id: number;
  root: string;
  name: string;
  mode: 'shared' | 'isolated';
  state: TargetState;
  isPaused: boolean;
  isConnected: boolean;
  priority: number;
  bytesDone: number;
  bytesTotal: number;
  percent: number;
  filesDone: number;
  filesTotal: number;
  filesFailed: number;
  filesSkipped: number;
  filesRecopied: number;
  /** Escribe sin la caché del sistema (discos internos y red, como el Copier). */
  unbuffered: boolean;
  filesRecopying: number;
  filesCancelled: number;
  filesCancelledRecent: number;
  elapsedSeconds: number;
  device?: { format: string; freeBytes: number; totalBytes: number; kind: DeviceKind };
  speed: number;
  etaSeconds?: number;
  now: { name: string; percent: number }[];
}

export interface Snapshot {
  targets: TargetView[];
  /** Volúmenes que se están leyendo ahora; targetIds: los destinos que están en ese volumen. */
  readers: { root: string; name: string; targetIds: number[] }[];
  sharedRamInUse: number;
  sharedRamCapacity: number;
  systemRamTotal: number;
  systemRamAvailable?: number;
  sessionBytes: number;
  sessionFiles: number;
  sessionPercent: number;
}

export interface FeedItem {
  seq: number;
  at: string;
  level: 'ok' | 'bad' | 'warn' | 'mute' | 'acc';
  text: string;
}

async function call<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(BASE + path, {
    ...init,
    headers: init?.body ? { 'content-type': 'application/json' } : undefined,
  });
  if (!response.ok) {
    const body = await response.json().catch(() => null);
    throw new Error(body?.error ?? `Error ${response.status}`);
  }
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const api = {
  health: () => call<{ ok: boolean }>('/health'),
  devices: () => call<Device[]>('/devices'),
  snapshot: () => call<Snapshot>('/snapshot'),
  events: (after: number) => call<FeedItem[]>(`/events?after=${after}`),
  addTarget: (root: string) =>
    call<{ id: number }>('/targets', { method: 'POST', body: JSON.stringify({ root }) }),
  settings: () => call<AppSettings>('/settings'),
  /** Guarda solo lo que se pasa; devuelve los ajustes completos. */
  saveSettings: (change: Partial<AppSettings>) => call<AppSettings>('/settings', { method: 'POST', body: JSON.stringify(change) }),
  targetAction: (id: number, action: 'pause' | 'resume' | 'cancel' | 'priority' | 'open', delta?: number) =>
    call<void>(`/targets/${id}/${action}`, { method: 'POST', body: JSON.stringify({ delta: delta ?? 1 }) }),
  pauseAll: () => call<void>('/pause-all', { method: 'POST' }),
  resumeAll: () => call<void>('/resume-all', { method: 'POST' }),
  copy: (paths: string[], targetIds?: number[], onlyFiles?: boolean) =>
    call<{ jobId: number }>('/copy', { method: 'POST', body: JSON.stringify({ paths, targetIds, onlyFiles }) }),
};

export function formatBytes(bytes: number): string {
  if (bytes >= 1e12) return `${(bytes / 1e12).toFixed(1)} TB`;
  if (bytes >= 1e9) return `${(bytes / 1e9).toFixed(1)} GB`;
  if (bytes >= 1e6) return `${(bytes / 1e6).toFixed(0)} MB`;
  if (bytes >= 1e3) return `${(bytes / 1e3).toFixed(0)} KB`;
  return `${bytes} B`;
}

export function formatSpeed(bytesPerSecond: number): string {
  return bytesPerSecond > 0 ? `${formatBytes(bytesPerSecond)}/s` : '—';
}

export function formatEta(seconds?: number): string {
  if (seconds == null) return '—';
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  const s = seconds % 60;
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`;
}

// La RAM se cuenta en binario (24 GB de un Mac son 24 × 1024³).
export function formatRam(bytes: number): string {
  const gib = bytes / 1024 ** 3;
  return gib >= 1 ? `${gib.toFixed(1)} GB` : `${Math.round(bytes / 1024 ** 2)} MB`;
}

/** Reloj como el Copier: 00:20:25. */
export function formatClock(seconds?: number): string {
  if (seconds == null) return '—';
  const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = seconds % 60;
  return [h, m, s].map(n => String(n).padStart(2, '0')).join(':');
}
