// Cliente de la API local del engine (proceso .NET en 127.0.0.1:5199).
const BASE = 'http://127.0.0.1:5199/api';
// El publicador de Telegram de la demo es otro proceso .NET (xpress-copy-telegram, 127.0.0.1:5201):
// no forma parte del motor y solo existe en esta app.
const TELEGRAM_BASE = 'http://127.0.0.1:5201/api';

/** Tipo de dispositivo, como en el Copier (lo decide la app, no el engine). */
export type DeviceKind = 'boot' | 'hdd' | 'external' | 'memory' | 'cell' | 'network';

/** Modos de estructura, los del Copier. */
export type StructureMode = 'preserve' | 'keepFolder' | 'onlyFiles' | 'customFolder' | 'noStructure' | 'topFolder';

/** Modos de indexado del explorador: no, solo la raíz, dos niveles o todo. */
export type IndexDepthMode = 'off' | 'root' | 'two' | 'full';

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
  /** RAM por dispositivo, en MB (256–4096). */
  processRamMb: number;
  /** RAM extra por dispositivo para aceptar ficheros, en MB (0–1024). */
  extraRamMb: number;
  /** RAM libre que nunca se ocupa, en GB (0–8). */
  freeRamGb: number;
  /** Techo del reparto compartido (suma de todos los destinos), en MB. 0 = automático (RAM del sistema − reserva); manual hasta la RAM del equipo. Se aplica al reiniciar. */
  sharedRamMb: number;
  /** `bounded` acota al dispositivo lento (como el Copier); `throughput` deja adelantar a los rápidos. */
  memoryMode: 'bounded' | 'throughput';
  /** Nivel de los ajustes de memoria: `basic` e `balanced` aplican el preset del engine; `advanced` deja tocarlo todo. */
  memoryPreset: MemoryPreset;
  /** Catálogo de niveles resuelto por el engine para este equipo (solo lectura). */
  memory?: MemoryInfo;
  /** Indexado por categoría: discos y red, memorias, celulares. */
  indexDisk: IndexDepthMode;
  indexMemory: IndexDepthMode;
  indexCell: IndexDepthMode;
  /** Al soltar en el explorador, usar la estructura de la categoría (si no, como un explorador). */
  explorerStructureDisk: boolean;
  explorerStructureMemory: boolean;
  explorerStructureCell: boolean;
  /** Al mover: el origen va a la papelera (`recycle`, por defecto) o se borra sin más (`delete`). */
  moveRemoval: MoveRemoval;
  /** Ajustes del engine (Configuración › General). Estos cinco valen al reiniciar la app. */
  copyEmptyFiles: boolean;
  sharedChunkMb: number;
  watchFolders: boolean;
  recordOutsideDeletes: boolean;
  recordOutsideCopies: boolean;
  /** Y estos, al conectar cada dispositivo. Los pequeños por copia directa: solo discos. */
  smallFiles: 'direct' | 'shared';
  smallFileLimitKb: number;
  verifySize: boolean;
  autoRequeueNoRoom: boolean;
  /** Hay ajustes del engine guardados que el engine en marcha aún no usa (solo lectura). */
  copyRestartRequired?: boolean;
}

/** Nivel de memoria que define el engine. */
export type MemoryPreset = 'basic' | 'balanced' | 'advanced';

/** Un nivel con sus valores ya resueltos para este equipo; `null` en Avanzado: manda lo que haya. */
export interface MemoryPresetInfo {
  id: MemoryPreset;
  label: string;
  /** RAM del PC para el que está pensado el nivel (0 en Avanzado). */
  targetPcRamGb: number;
  /** Techo nominal del nivel (0 en Avanzado), para saber si se recortó a este equipo. */
  nominalSharedRamMb: number;
  /** Avanzado no impone valores: el servidor omite estos campos. */
  mode?: 'bounded' | 'throughput' | null;
  sharedRamMb?: number | null;
  processRamMb?: number | null;
  extraRamMb?: number | null;
  freeRamGb?: number | null;
  limitRam?: boolean | null;
}

/** Lo que el engine da al cliente: los tres niveles, el recomendado y si el techo espera reinicio. */
export interface MemoryInfo {
  preset: MemoryPreset;
  recommended: MemoryPreset;
  systemRamTotal: number;
  restartRequired: boolean;
  presets: MemoryPresetInfo[];
}

/** Copiar, o dejar el destino igual que lo tirado. */
export type CopyMode = 'copy' | 'differences' | 'mirror' | 'sync';
/** Lo que hace una tirada: un modo del engine, o mover (copiar y quitar el origen cuando todos los destinos lo tienen). */
export type DropMode = CopyMode | 'move';
/** Cómo se quita el origen al mover: borrado o a la papelera. */
export type MoveRemoval = 'delete' | 'recycle';

export interface SyncPreview {
  targetId: number;
  name: string;
  refused?: string | null;
  scopes: string[];
  delete: { path: string; length: number }[];
  deleteCount: number;
  deleteBytes: number;
  moveCount: number;
  copyCount: number;
  copyBytes: number;
}

/** Lo que quitaría de un destino una tirada con Ctrl (quitar tirando). */
export interface RemovePreview {
  targetId: number;
  name: string;
  refused?: string | null;
  removeCount: number;
  removeBytes: number;
  differentCount: number;
  different: string[];
  missing: number;
}

export type TargetState = 'copy' | 'off' | 'paused' | 'queued' | 'done' | 'errors' | 'idle' | 'cancelled';

export interface Device {
  id: string;
  name: string;
  /** Alias que le puso el usuario (Pepe, Ana…); si lo tiene, se muestra en lugar del nombre. */
  alias?: string | null;
  root: string;
  totalBytes: number;
  freeBytes: number;
  format: string;
  isSystem: boolean;
  kind: DeviceKind;
  /** El tipo detectado; distinto de kind si se cambió a mano. */
  detectedKind: DeviceKind;
  /** Conexión del disco como texto: USB, SATA, NVMe, SAS, RAID… (vacío si no se sabe). */
  bus: string;
  model?: string;
  /** Sale en Destinos y recibe copias. */
  visible: boolean;
  /** Desde el explorador se puede borrar en él. */
  canDelete: boolean;
  /** Cuánto indexa el explorador: off, root, two o full (lo suyo o lo de su categoría). */
  indexDepth: IndexDepthMode;
  /** Profundidad de su categoría: se aplica al marcar «Indexar» sin override propio. */
  indexCategory: IndexDepthMode;
  /** Progreso del indexado (null si no indexa o aún no se ha creado). */
  index?: DeviceIndexView | null;
  targetId?: number;
}

/** Una carpeta de red registrada (\\servidor\\recurso o una carpeta montada). */
export interface NetworkShare {
  path: string;
  online: boolean;
  checkedUtc?: string | null;
  error?: string | null;
}

/** La app en otros equipos de la red. */
/** Lo que otro equipo copia (o acaba de copiar) a un disco de este. */
export interface NetworkIncoming {
  device: string; deviceName: string; file?: string | null; fileBytes: number; fileLength: number;
  files: number; bytes: number; active: boolean; lastUtc: string;
}

export interface NetworkStatus {
  enabled: boolean;
  self?: { id: string; name: string; port: number; addresses: string[] } | null;
  /** Código para emparejar mientras vale (dura 5 minutos). */
  code?: { code: string; expires: string } | null;
  /** Equipos con la app vistos en la red (o añadidos por IP) y aún sin emparejar. */
  found: { id: string; name: string; address: string; port: number; manual: boolean }[];
  /** Equipos emparejados: sus discos salen en Dispositivos. */
  peers: { id: string; name: string; address: string; port: number; online: boolean; error?: string | null; devices: number; checkedUtc?: string | null; incoming: NetworkIncoming[] }[];
}

/** La página en vivo para los clientes: solo lectura, en su propio puerto (5202), apagada de fábrica. */
/**
 * Telegram: publicar en un canal cómo va cada dispositivo. Lo lleva el proceso de la demo
 * (xpress-copy-telegram), no el engine; el token nunca vuelve del proceso.
 */
export interface TelegramStatus {
  /** El publicador está en marcha y puede hablar con Telegram. */
  available: boolean;
  enabled: boolean;
  hasToken: boolean;
  /** El @usuario del bot (sin la arroba), si hay token. */
  bot?: string | null;
  /** @canal o el número del chat. */
  chat: string;
  /** Cada cuántos segundos se actualiza el canal. */
  interval: number;
  /** El último error de Telegram, en claro. */
  error?: string | null;
  lastSent?: string | null;
}

export interface LiveStatus {
  /** Este servidor puede abrirla (arrancado con red). */
  available: boolean;
  enabled: boolean;
  /** Enseñar el nombre del fichero que se copia; de fábrica, no. */
  showFiles: boolean;
  running: boolean;
  port: number;
  addresses: string[];
  error?: string | null;
}

export interface DeviceIndexView {
  depth: IndexDepthMode;
  folders: number;
  pending: number;
  complete: boolean;
  reads: number;
}

export interface TargetView {
  id: number;
  root: string;
  /** Lo que se muestra: el alias si lo tiene; si no, el nombre del dispositivo. */
  name: string;
  /** El alias, si lo tiene (entonces deviceName es el nombre real del dispositivo). */
  alias?: string | null;
  deviceName?: string;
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
  /** La lista «No caben»: no cuenta en los ficheros ni en los bytes del dispositivo. */
  filesNoRoom: number;
  bytesNoRoom: number;
  /** Lo que aún falta por escribir en el dispositivo. */
  bytesRemaining: number;
  /** El libre de ahora medido por el engine (estable mientras copia); null si no se sabe. */
  freeBytes?: number | null;
  /** El libre que le quedará al terminar su trabajo; null si el dispositivo no dice su libre. */
  freeAfter?: number | null;
  filesSkipped: number;
  filesRecopied: number;
  /** Escribe sin la caché del sistema (discos internos y red, como el Copier). */
  unbuffered: boolean;
  filesRecopying: number;
  /** Lo que avanza la barra (incluye las recopias); bytesDone/bytesTotal es lo entregado, lo que cuenta. */
  progressDone: number;
  progressTotal: number;
  filesCancelled: number;
  filesCancelledRecent: number;
  elapsedSeconds: number;
  device?: { id: string; name: string; alias?: string | null; format: string; freeBytes: number; totalBytes: number; kind: DeviceKind; detectedKind: DeviceKind; bus: string };
  /** Media de la sesión: estadísticas y tiempo que queda. */
  speed: number;
  /** La del momento: la media de las 3 muestras de 1 s. */
  currentSpeed: number;
  /** Lo leído que espera en RAM a escribirse aquí, y su tope. */
  ramInUse: number;
  ramLimit: number;
  etaSeconds?: number;
  /** El fichero que se escribe ahora. */
  current?: { name: string; percent: number } | null;
  /** Ficheros ya leídos que esperan su turno en este destino. */
  queued: number;
  /** Borrando en segundo plano (desde el explorador): ficheros hechos de cuántos. */
  deleting?: { files: number; total: number; queued: number } | null;
  /** Cómo va el indexado del explorador en su dispositivo (null si no indexa). */
  index?: DeviceIndexView | null;
  /** Ficheros en su lista de trabajo (copiados, por copiar, con error y cancelados). */
  workCount: number;
}

export type ReaderState = 'reading' | 'waitingFreeRam' | 'waitingWriters' | 'waitingPaused' | 'finished' | 'idle' | 'paused';

/** Un lector: el compartido de un volumen de origen, o el propio de un destino aislado. */
export interface ReaderView {
  /** Identidad del lector: la misma aunque cambie el disco del que lee. */
  id: string;
  /** Ficheros que lee ahora. */
  reading: number;
  /** Trabajadores: cuántos ficheros lee a la vez como mucho (de su disco y de cada ayudante). */
  parallel: number;
  /** Discos que le ayudan: leen parte de lo pendiente. */
  helpers: ReaderHelperView[];
  /** Lo pausaron: no empieza ningún fichero nuevo hasta continuarlo. */
  paused: boolean;
  root: string;
  name: string;
  isIsolated: boolean;
  targetId?: number;
  file?: string;
  fileLength: number;
  fileRead: number;
  bytesRead: number;
  filesRead: number;
  /** Lo leído en la sesión más lo que le queda. */
  bytesTotal: number;
  filesTotal: number;
  speed: number;
  state: ReaderState;
  /** Destinos a los que va el fichero que lee ahora. */
  targetIds: number[];
  /** Destinos que están en el volumen que lee (origen y destino a la vez). */
  sourceOfTargetIds: number[];
}

export interface ReaderHelperView {
  name: string;
  folder: string;
  volume: string;
  reading: number;
  filesRead: number;
  bytesRead: number;
  speed: number;
}

export interface ReaderHelperResult {
  added: boolean;
  error?: string;
  folder?: string;
  files: number;
  bytes: number;
}

/** Trabajadores de un lector, como mucho. */
export const maxReaderWorkers = 5;

/** Cambiar lector: si no se cambió, por qué y qué falta en el nuevo. */
export interface SwitchReaderResult {
  switched: boolean;
  error?: string;
  fromFolder?: string;
  toFolder: string;
  files: number;
  bytes: number;
  missing: string[];
  missingCount: number;
}

export interface Snapshot {
  targets: TargetView[];
  /** Lectores con trabajo ahora. */
  readers: ReaderView[];
  sharedRamInUse: number;
  sharedRamCapacity: number;
  /** Búferes libres guardados en el pool (memoria que el engine puede devolver). */
  sharedRamRetained: number;
  /** El techo compartido es automático (RAM del sistema − reserva), no un valor fijado. */
  sharedRamAuto?: boolean;
  /** Modo del lector compartido. */
  memoryMode: 'bounded' | 'throughput';
  /** Nivel con el que está corriendo el engine. */
  memoryPreset?: MemoryPreset;
  /** Memoria real del proceso (lo que ve el sistema), no la contabilidad del engine. */
  process: ProcessMemoryView;
  systemRamTotal: number;
  systemRamAvailable?: number;
  sessionBytes: number;
  sessionFiles: number;
  sessionPercent: number;
  /** Pausa general: todo el trabajo de la app está en pausa. */
  paused: boolean;
  /** Salud de los servicios de fondo: el engine sigue vivo aunque algo falle. */
  health?: EngineHealthView | null;
}

export interface ProcessMemoryView {
  workingSet: number;
  privateBytes: number;
  gcHeap: number;
  committed: number;
}

export interface EngineMemoryView {
  mode: 'bounded' | 'throughput';
  sharedRamInUse: number;
  sharedRamCapacity: number;
  sharedRamRetained: number;
  sharedRamAuto?: boolean;
  process: ProcessMemoryView;
}

export interface EngineHealthView {
  state: 'Healthy' | 'Degraded' | 'Recovering' | 'Stopped';
  component?: string | null;
  reason?: string | null;
  faults: number;
}

export interface FeedItem {
  seq: number;
  at: string;
  level: 'ok' | 'bad' | 'warn' | 'mute' | 'acc';
  text: string;
}

/** Una copia sin terminar (de la vez anterior) o una sesión guardada con nombre. */
export interface SessionView {
  /** Solo en las guardadas. */
  name?: string;
  savedAt: string;
  devices: { root: string; name: string; files: number; bytes: number }[];
  files: number;
  bytes: number;
}

/** Error de la API con su código (409: ya existe). */
export class ApiError extends Error {
  readonly status: number;
  constructor(message: string, status: number) { super(message); this.status = status; }
}

async function callAt<T>(base: string, path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(base + path, {
    ...init,
    headers: init?.body ? { 'content-type': 'application/json' } : undefined,
  });
  if (!response.ok) {
    const body = await response.json().catch(() => null);
    throw new ApiError(body?.error ?? `Error ${response.status}`, response.status);
  }
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

const call = <T,>(path: string, init?: RequestInit): Promise<T> => callAt(BASE, path, init);
const callTelegram = <T,>(path: string, init?: RequestInit): Promise<T> => callAt(TELEGRAM_BASE, path, init);

/** Estado de un fichero del destino para el engine en esta sesión. */
export type EntryState = 'none' | 'delivered' | 'copying' | 'queued' | 'failed' | 'partial';
export interface BrowseEntry {
  name: string; path: string; isFolder: boolean; length: number; modified: string | null;
  state: EntryState; progress: number; pending: number; failed: number;
  /** En carpetas, si ya se leyeron (memoria del explorador): elementos y tamaño de todo lo de dentro. */
  items?: number | null; size?: number | null;
}
export interface FolderListing {
  folder: string; free: number; total: number; entries: BrowseEntry[];
  /** Versión de la carpeta vigilada (-1 si no se vigila) y si el sistema avisa de sus cambios. */
  version: number; watching: boolean;
}
export interface SearchResult { truncated: boolean; entries: BrowseEntry[] }

/** Un fichero de la lista de trabajo de un destino (GET /api/targets/{id}/work). */
export type WorkState = 'queued' | 'copying' | 'done' | 'failed' | 'noroom' | 'cancelled';
export interface WorkItem {
  /** La transferencia (para cancelarla o adelantarla); 0 si ya terminó. */
  id: number;
  path: string;
  length: number;
  state: WorkState;
  written: number;
  /** Se pidió copiarlo primero. */
  first: boolean;
  reason?: string | null;
}

/** Lo hecho hoy (GET /api/today). Fechas en UTC. */
export interface DayView {
  date: string;
  totals: { devices: number; files: number; bytes: number; recopies: number; errors: number; deleted: number; deletedBytes: number };
  devices: DayDevice[];
}
export interface DayDevice {
  session: string; name: string; kind: string; root: string; start: string; end: string;
  files: number; bytes: number; recopies: number; errors: number; speed: number; deleted: number; deletedBytes: number;
  /** deleted: borrado del dispositivo (no copiado). */
  items: { path: string; size: number; at: string; repeat: boolean; failed: boolean; deleted: boolean; reason?: string }[];
}

/**
 * Otro equipo emparejado, manejado desde aquí: lo mismo que la pantalla de Destinos, pedido a su
 * app a través de la nuestra (que reenvía por TLS). Lo que no está aquí no se puede hacer allí.
 */
export const peerApi = (peer: string) => ({
  snapshot: () => call<Snapshot>(`/peers/${peer}/snapshot`),
  pause: () => call<void>(`/peers/${peer}/pause`, { method: 'POST' }),
  resume: () => call<void>(`/peers/${peer}/resume`, { method: 'POST' }),
  targetAction: (id: number, action: 'pause' | 'resume' | 'cancel' | 'priority' | 'unpriority' | 'retry', delta?: number) =>
    call<void>(`/peers/${peer}/targets/${id}/${action}`, { method: 'POST', body: JSON.stringify({ delta: delta ?? 1 }) }),
});

export const api = {
  /** Abre la documentación en el navegador del sistema, en la página indicada (la servida por el propio servidor, sin conexión). */
  openDocs: (page = 'index') => call<{ url: string }>(`/docs/open?page=${encodeURIComponent(page)}`, { method: 'POST' }),
  health: () => call<{ ok: boolean; engine?: EngineHealthView | null; memory?: EngineMemoryView }>('/health'),
  devices: () => call<Device[]>('/devices'),
  /** Carpetas de red registradas a mano y si responden. */
  networkShares: () => call<NetworkShare[]>('/network-shares'),
  addNetworkShare: (path: string) =>
    call<NetworkShare[]>('/network-shares', { method: 'POST', body: JSON.stringify({ path }) }),
  removeNetworkShare: (path: string) =>
    call<NetworkShare[]>(`/network-shares?path=${encodeURIComponent(path)}`, { method: 'DELETE' }),
  /** La red: este equipo, los que se ven y los emparejados. */
  network: () => call<NetworkStatus>('/network'),
  live: () => call<LiveStatus>('/live'),
  setLive: (change: { enabled?: boolean; showFiles?: boolean }) =>
    call<LiveStatus>('/live', { method: 'POST', body: JSON.stringify(change) }),
  /** Abre la página en vivo en el navegador de este equipo (la enciende si está apagada). */
  /** Abre la página en vivo en el navegador por esa dirección (o la más a mano); la enciende si hace falta. */
  openLive: (address?: string) => call<LiveStatus>('/live/open', { method: 'POST', body: JSON.stringify({ address: address ?? null }) }),
  telegram: () => callTelegram<TelegramStatus>('/telegram'),
  /** Token vacío lo borra; uno nuevo se comprueba con Telegram antes de guardarlo. */
  setTelegram: (change: { token?: string; chat?: string; enabled?: boolean; interval?: number }) =>
    callTelegram<TelegramStatus>('/telegram', { method: 'POST', body: JSON.stringify(change) }),
  /** Manda un mensaje de prueba al canal. */
  testTelegram: () => callTelegram<TelegramStatus>('/telegram/test', { method: 'POST' }),
  /** Crea un código para que otro equipo se empareje con este. */
  networkCode: () => call<NetworkStatus>('/network/code', { method: 'POST' }),
  /** Busca la app en esa IP y la añade a la lista. */
  networkProbe: (address: string) =>
    call<NetworkStatus>('/network/probe', { method: 'POST', body: JSON.stringify({ address }) }),
  /** Empareja con el equipo de esa IP usando el código que enseña su pantalla. */
  networkPair: (address: string, port: number, code: string) =>
    call<NetworkStatus>('/network/pair', { method: 'POST', body: JSON.stringify({ address, port, code }) }),
  networkUnpair: (id: string) => call<NetworkStatus>(`/network/peers/${id}`, { method: 'DELETE' }),
  snapshot: () => call<Snapshot>('/snapshot'),
  events: (after: number) => call<FeedItem[]>(`/events?after=${after}`),
  /** Guarda en Descargas un .zip con el resumen, el registro, el historial, los ajustes y las sesiones, y lo muestra en el Finder. */
  exportLog: () => call<{ path: string }>('/log/export', { method: 'POST' }),
  /** Muestra u oculta dispositivos (se recuerda). Uno visible se activa como destino. */
  setDevicesVisible: (ids: string[], visible: boolean) =>
    call<Device[]>('/devices/visible', { method: 'POST', body: JSON.stringify({ ids, visible }) }),
  /** Deja o no borrar desde el explorador en esos dispositivos (se recuerda). */
  setDevicesCanDelete: (ids: string[], allowed: boolean) =>
    call<Device[]>('/devices/delete-allowed', { method: 'POST', body: JSON.stringify({ ids, allowed }) }),
  /** Profundidad de indexado de esos dispositivos; null vuelve a la de su categoría. */
  setDevicesIndex: (ids: string[], depth: IndexDepthMode | null) =>
    call<Device[]>('/devices/index', { method: 'POST', body: JSON.stringify({ ids, depth }) }),
  settings: () => call<AppSettings>('/settings'),
  /** Cambia el tipo de un dispositivo; null vuelve al detectado. */
  setDeviceKind: (id: string, kind: DeviceKind | null) =>
    call<Device[]>('/devices/kind', { method: 'POST', body: JSON.stringify({ id, kind }) }),
  /** Pone o quita (null o vacío) el alias de un dispositivo: se muestra en Destinos y en la página en vivo. */
  setDeviceAlias: (id: string, alias: string | null) =>
    call<Device[]>('/devices/alias', { method: 'POST', body: JSON.stringify({ id, alias }) }),
  /** Guarda solo lo que se pasa; devuelve los ajustes completos. */
  saveSettings: (change: Partial<AppSettings>) => call<AppSettings>('/settings', { method: 'POST', body: JSON.stringify(change) }),
  targetAction: (id: number, action: 'pause' | 'resume' | 'cancel' | 'priority' | 'unpriority' | 'open' | 'retry', delta?: number) =>
    call<void>(`/targets/${id}/${action}`, { method: 'POST', body: JSON.stringify({ delta: delta ?? 1 }) }),
  /** Abre en el Finder / Explorador la raíz, una carpeta del destino, o señala un fichero en la suya. */
  reveal: (id: number, path = '') => call<void>(`/targets/${id}/open`, { method: 'POST', body: JSON.stringify({ path }) }),
  /** Abre un fichero del destino con su aplicación. */
  launch: (id: number, path: string) => call<void>(`/targets/${id}/launch`, { method: 'POST', body: JSON.stringify({ path }) }),
  /** Explorador interno: una carpeta del destino con el estado de cada fichero. */
  browse: (id: number, path: string) => call<FolderListing>(`/targets/${id}/browse?path=${encodeURIComponent(path)}`),
  /** ¿Cambió la carpeta desde esa versión? No lee el disco. */
  changed: (id: number, path: string, since: number) =>
    call<{ version: number; changed: boolean; watching: boolean }>(`/targets/${id}/changed?path=${encodeURIComponent(path)}&since=${since}`),
  /** Busca por nombre en la carpeta y todo lo de dentro (sin mayúsculas ni tildes). */
  search: (id: number, path: string, q: string, signal?: AbortSignal) =>
    call<SearchResult>(`/targets/${id}/search?path=${encodeURIComponent(path)}&q=${encodeURIComponent(q)}`, { signal }),
  createFolder: (id: number, path: string, name: string) =>
    call<{ path: string }>(`/targets/${id}/folder`, { method: 'POST', body: JSON.stringify({ path, name }) }),
  rename: (id: number, path: string, name: string) =>
    call<{ path: string }>(`/targets/${id}/rename`, { method: 'POST', body: JSON.stringify({ path, name }) }),
  work: (id: number) => call<WorkItem[]>(`/targets/${id}/work`),
  cancelWork: (id: number, ids: number[]) =>
    call<{ cancelled: number }>(`/targets/${id}/work/cancel`, { method: 'POST', body: JSON.stringify({ ids }) }),
  removeWork: (id: number, ids: number[]) =>
    call<{ removed: number }>(`/targets/${id}/work/remove`, { method: 'POST', body: JSON.stringify({ ids }) }),
  /** «No caben»: encolar otra vez los elegidos (todos si no se pasa ninguno). Lo que siga sin caber vuelve a la lista. */
  requeueNoRoom: (id: number, ids?: number[]) =>
    call<{ requeued: number; jobId?: number | null }>(`/targets/${id}/work/requeue`, { method: 'POST', body: JSON.stringify({ ids: ids ?? [] }) }),
  /** Vacía «No caben». */
  clearNoRoom: (id: number) => call<{ cleared: number }>(`/targets/${id}/work/clear-noroom`, { method: 'POST' }),
  firstWork: (id: number, ids: number[]) =>
    call<{ first: number }>(`/targets/${id}/work/first`, { method: 'POST', body: JSON.stringify({ ids }) }),
  deleteEntries: (id: number, paths: string[]) =>
    call<{ files: number; bytes: number; running: boolean; queued: number; failed: { path: string; reason: string }[] }>(`/targets/${id}/delete`, { method: 'POST', body: JSON.stringify({ paths }) }),
  pause: () => call<void>('/pause', { method: 'POST' }),
  resume: () => call<void>('/resume', { method: 'POST' }),
  /** Clonar lista: los destinos reciben lo que tiene el origen, en la misma ruta. */
  clone: (fromId: number, toIds: number[]) =>
    call<{ jobId: number }>('/clone', { method: 'POST', body: JSON.stringify({ fromId, toIds }) }),
  /** La copia sin terminar de la vez anterior (apagón, cierre), si la hay. */
  recovery: () => call<SessionView | undefined>('/recovery'),
  continueRecovery: () => call<void>('/recovery/continue', { method: 'POST' }),
  discardRecovery: () => call<void>('/recovery/discard', { method: 'POST' }),
  saveRecovery: (name: string, replace = false) =>
    call<void>('/recovery/save', { method: 'POST', body: JSON.stringify({ name, replace }) }),
  sessions: () => call<SessionView[]>('/sessions'),
  loadSession: (name: string) => call<void>(`/sessions/${encodeURIComponent(name)}/load`, { method: 'POST' }),
  deleteSession: (name: string) => call<void>(`/sessions/${encodeURIComponent(name)}`, { method: 'DELETE' }),
  /** Lo hecho hoy, del historial del engine. */
  today: () => call<DayView>('/today'),
  /** Guarda el día en un HTML en Descargas y lo muestra en el Finder / Explorador. */
  switchReader: (root: string, to: string) =>
    call<SwitchReaderResult>('/readers/switch', { method: 'POST', body: JSON.stringify({ root, to }) }),
  setReaderWorkers: (root: string, value: number) =>
    call<{ parallel: number }>('/readers/parallel', { method: 'POST', body: JSON.stringify({ root, value }) }),
  helpReader: (root: string, folder: string) =>
    call<ReaderHelperResult>('/readers/help', { method: 'POST', body: JSON.stringify({ root, folder }) }),
  unhelpReader: (root: string, folder: string) =>
    call<void>('/readers/unhelp', { method: 'POST', body: JSON.stringify({ root, folder }) }),
  pauseReader: (root: string) => call<void>('/readers/pause', { method: 'POST', body: JSON.stringify({ root }) }),
  resumeReader: (root: string) => call<void>('/readers/resume', { method: 'POST', body: JSON.stringify({ root }) }),
  cancelReader: (root: string) =>
    call<{ cancelled: number }>('/readers/cancel', { method: 'POST', body: JSON.stringify({ root }) }),
  exportToday: () => call<{ path: string }>('/today/export', { method: 'POST' }),
  /** «explorer»: soltado en el explorador de un destino, en «folder» (vacía: la raíz). */
  copy: (paths: string[], targetIds?: number[], onlyFiles?: boolean, mode: CopyMode = 'copy', folder?: string, explorer?: boolean, move?: MoveRemoval) =>
    call<{ jobId: number }>('/copy', { method: 'POST', body: JSON.stringify({ paths, targetIds, onlyFiles, mode, folder, explorer, move }) }),
  /** Quitar tirando (Ctrl al soltar): lo que se quitaría de cada destino, sin tocar nada. */
  removePreview: (paths: string[], targetIds: number[] | undefined, onlyFiles: boolean, folder?: string, explorer?: boolean) =>
    call<RemovePreview[]>('/remove/preview', { method: 'POST', body: JSON.stringify({ paths, targetIds, onlyFiles, mode: 'copy', folder, explorer }) }),
  /** Quitar tirando: quita de verdad (en segundo plano; el resultado va al registro). */
  remove: (paths: string[], targetIds: number[] | undefined, onlyFiles: boolean, folder?: string, explorer?: boolean) =>
    call<{ started: number }>('/remove', { method: 'POST', body: JSON.stringify({ paths, targetIds, onlyFiles, mode: 'copy', folder, explorer }) }),
  /** Lo que haría una tirada en cada destino, sin tocar nada. */
  copyPreview: (paths: string[], targetIds: number[] | undefined, onlyFiles: boolean, mode: CopyMode) =>
    call<SyncPreview[]>('/copy/preview', { method: 'POST', body: JSON.stringify({ paths, targetIds, onlyFiles, mode }) }),
};

/**
 * El único formateador de tamaños. Base 1024, como Windows y el Copier: 10 × 1024³ bytes son «10.0 GB».
 * El engine solo da bytes; las unidades son cosa de la interfaz.
 */
export function formatBytes(bytes: number): string {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit++; }
  return unit === 0 ? `${bytes} B` : `${value.toFixed(unit >= 3 ? 1 : 0)} ${units[unit]}`;
}

/** Copiando se ve la velocidad del momento (últimos 3 s); si no, la media de la sesión. */
export const shownSpeed = (t: { state: string; speed: number; currentSpeed: number }) =>
  t.state === 'copy' ? t.currentSpeed : t.speed;

export const speedTip = (t: { state: string; speed: number; currentSpeed: number; elapsedSeconds?: number; etaSeconds?: number }) =>
  ['Velocidad',
    ...(t.state === 'copy' ? [`Ahora (últimos 3 s)\t${formatSpeed(t.currentSpeed)}`] : []),
    `Media de la sesión\t${formatSpeed(t.speed)}`,
    ...(t.elapsedSeconds ? [`Tiempo trabajando\t${formatClock(t.elapsedSeconds)}`] : []),
    ...(t.state === 'copy' && t.etaSeconds != null ? [`Queda\t${formatEta(t.etaSeconds)}`] : []),
  ].join('\n');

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


/** Reloj como el Copier: 00:20:25. */
export function formatClock(seconds?: number): string {
  if (seconds == null) return '—';
  const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = seconds % 60;
  return [h, m, s].map(n => String(n).padStart(2, '0')).join(':');
}

/** Hora en 12 h: «2:05 PM» (con segundos: «2:05:09 PM»). */
export function formatTime(value: string | Date, seconds = false): string {
  const d = typeof value === 'string' ? new Date(value) : value;
  const h = d.getHours(), pad = (n: number) => String(n).padStart(2, '0');
  return `${h % 12 || 12}:${pad(d.getMinutes())}${seconds ? `:${pad(d.getSeconds())}` : ''} ${h < 12 ? 'AM' : 'PM'}`;
}

/** Fecha corta y legible: «3 dic, 2:05 PM». */
export function formatWhen(iso: string): string {
  const d = new Date(iso);
  return `${d.toLocaleDateString('es-ES', { day: 'numeric', month: 'short' })}, ${formatTime(d)}`;
}
