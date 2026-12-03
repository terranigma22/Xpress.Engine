// Cliente de la API local del engine (proceso .NET en 127.0.0.1:5199).
const BASE = 'http://127.0.0.1:5199/api';

export type TargetState = 'copy' | 'off' | 'paused' | 'queued' | 'done' | 'idle';

export interface Device {
  name: string;
  root: string;
  totalBytes: number;
  freeBytes: number;
  format: string;
  isSystem: boolean;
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
  speed: number;
  etaSeconds?: number;
  now: { name: string; percent: number }[];
}

export interface Snapshot {
  targets: TargetView[];
  readers: string[];
  sharedRamInUse: number;
  sharedRamCapacity: number;
  systemRamTotal: number;
  systemRamAvailable?: number;
  sessionBytes: number;
  sessionFiles: number;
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
  settings: () => call<{ folder: string }>('/settings'),
  saveSettings: (folder: string) => call<void>('/settings', { method: 'POST', body: JSON.stringify({ folder }) }),
  targetAction: (id: number, action: 'pause' | 'resume' | 'cancel' | 'priority', delta?: number) =>
    call<void>(`/targets/${id}/${action}`, { method: 'POST', body: JSON.stringify({ delta: delta ?? 1 }) }),
  pauseAll: () => call<void>('/pause-all', { method: 'POST' }),
  resumeAll: () => call<void>('/resume-all', { method: 'POST' }),
  copy: (paths: string[], targetIds?: number[]) =>
    call<{ jobId: number }>('/copy', { method: 'POST', body: JSON.stringify({ paths, targetIds }) }),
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
