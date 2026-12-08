import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { api, formatBytes, peerApi, type AppSettings, type CopyMode, type DropMode, type Device, type FeedItem, type MoveRemoval, type RemovePreview, type SessionView, type Snapshot, type SyncPreview, type TargetView } from './api';
import { Icon } from './icons';
import { Confirm } from './Confirm';
import { FilterSelect } from './FilterSelect';
import { SortSelect } from './SortSelect';
import { StructureButtons } from './StructureButtons';
import { ModeButton } from './ModeButton';
import { DropChoice, type DropAsk } from './DropChoice';
import { CloneButton } from './CloneButton';
import { ViewButton } from './ViewButton';
import { Tooltip } from './Tooltip';
import { categoryOf, defaultSort, deviceName, isRemote, isEmptyFilter, matches, moveInOrder, noFilter, orderKey, sortTargets, structureOf, type DeviceFilter, type DeviceSort, type ViewKind, type ViewProps } from './model';
import { CompactList } from './views/CompactList';
import { ConfigView } from './views/ConfigView';
import { DetailedList } from './views/DetailedList';
import { LogView } from './views/LogView';
import { NetworkView } from './views/NetworkView';
import { SettingsView } from './views/SettingsView';
import { AliasDialog } from './AliasDialog';
import { KindMenuItems } from './KindMenu';
import { ReaderButtons } from './ReaderButtons';
import { ReaderList } from './ReaderList';
import { isMac, isWindows, modifiersNow, type Keys } from './platform';

const altName = isMac ? '⌥' : 'Alt';
// Quitar tirando: ⌘ en Mac (Control+clic es el menú contextual allí), Ctrl en Windows.
const removeName = isMac ? '⌘' : 'Ctrl';
const removeKey = (k: Keys) => (isMac ? k.meta : k.ctrl);
import { RecoveryBar } from './Recovery';
import { TileGrid } from './views/TileGrid';
import { TodayView } from './views/TodayView';
import { ExplorerView } from './views/ExplorerView';
import { useMarquee } from './useMarquee';
import { Marquee } from './Marquee';

type Action = 'pause' | 'resume' | 'cancel' | 'priority' | 'priorityDown' | 'unpriority' | 'retry';

// Un destino que es un disco de otro equipo: no sale en tus Destinos, sino en la página de su equipo.
const isRemoteTarget = (t: TargetView) => (t.device ? isRemote(t.device) : t.root.includes('xpress-remote'));
// Con trabajo de este equipo: su ficha en la página del otro enseña esta copia.
const busy = (t: TargetView) => t.state === 'copy' || t.state === 'queued' || t.state === 'paused';
type Page = 'targets' | 'today' | 'log' | 'settings' | 'network' | 'config';


function usePoll<T>(load: () => Promise<T>, ms: number): [T | undefined, boolean] {
  const [value, setValue] = useState<T>();
  const [online, setOnline] = useState(true);
  useEffect(() => {
    let alive = true;
    // La siguiente petición sale cuando llega la respuesta (nunca dos a la vez): si el servidor tarda,
    // la UI no amontona peticiones que luego llegan todas juntas.
    let timer: number | undefined;
    const tick = async () => {
      try { const v = await load(); if (alive) { setValue(v); setOnline(true); } }
      catch { if (alive) setOnline(false); }
      if (alive) timer = window.setTimeout(tick, ms);
    };
    void tick();
    return () => { alive = false; clearTimeout(timer); };
  }, [load, ms]);
  return [value, online];
}

export default function App() {
  const [snapshot, online] = usePoll<Snapshot>(api.snapshot, 400);
  const [devices] = usePoll<Device[]>(api.devices, 1500);
  const [feed, setFeed] = useState<FeedItem[]>([]);
  const [network] = usePoll(api.network, 3000);
  // Se abre en la página en que se dejó.
  const [page, setPage] = useState<Page>(() => {
    const saved = localStorage.getItem('page') as Page | null;
    return saved && ['targets', 'today', 'log', 'settings', 'network', 'config'].includes(saved) ? saved : 'targets';
  });
  const [view, setView] = useState<ViewKind>(() => (localStorage.getItem('view') as ViewKind) || 'detailed');
  const [selection, setSelection] = useState<number[]>([]);
  // Lector elegido: uno a la vez. Los botones de lector actúan sobre él.
  const [pickedReader, setReaderSel] = useState<string | null>(null);
  const [anchor, setAnchor] = useState<number>();
  const [filter, setFilter] = useState<DeviceFilter>(() => {
    try { return { ...noFilter, ...JSON.parse(localStorage.getItem('filter') ?? '{}') }; } catch { return noFilter; }
  });
  const [sort, setSort] = useState<DeviceSort>(() => {
    try { return { ...defaultSort, ...JSON.parse(localStorage.getItem('sort') ?? '{}') }; } catch { return defaultSort; }
  });
  // Orden manual: claves de dispositivo (también de los que no están conectados ahora, para que vuelvan a su sitio).
  const [manual, setManual] = useState<string[]>(() => {
    try { const v = JSON.parse(localStorage.getItem('manualOrder') ?? '[]'); return Array.isArray(v) ? v : []; } catch { return []; }
  });
  const [query, setQuery] = useState('');
  const [searching, setSearching] = useState(false);
  const [settings, setSettings] = useState<AppSettings>();
  // «Ficheros» forzado en la próxima tirada. También vale tener Alt pulsada al soltar.
  const [onlyNext, setOnlyNext] = useState(false);
  const [mode, setMode] = useState<DropMode>('copy');
  const [cloneOpen, setCloneOpen] = useState(false);
  const [aliasFor, setAliasFor] = useState<{ id: string; name: string; alias?: string | null } | null>(null);
  const modeRef = useRef<DropMode>('copy');
  // Quitar tirando (⌘ en Mac, Ctrl en Windows, al soltar): lo que se quitaría, para confirmar.
  const [removeAsk, setRemoveAsk] = useState<{ paths: string[]; ids?: number[]; only: boolean; folder?: string; explorer?: boolean; plans: RemovePreview[] } | null>(null);
  // Lo soltado con el botón derecho, esperando a que se elija qué hacer.
  const [dropAsk, setDropAsk] = useState<DropAsk | null>(null);
  const closeDropAsk = useCallback(() => setDropAsk(null), []);
  const [syncAsk, setSyncAsk] = useState<{ paths: string[]; ids?: number[]; only: boolean; mode: CopyMode; plans: SyncPreview[] } | null>(null);
  const onlyNextRef = useRef(false);
  const altRef = useRef(false);
  const [menu, setMenu] = useState<{ x: number; y: number } | null>(null);
  const [seenBad, setSeenBad] = useState(0);
  const [drag, setDrag] = useState<{ over?: number; folder?: string; remove?: boolean } | null>(null);
  const [error, setError] = useState<string>();
  const [ask, setAsk] = useState<{ ids: number[] } | null>(null);
  const [recovery, setRecovery] = useState<SessionView>();
  // Explorador interno abierto (sustituye a la lista): el destino y la carpeta. Se recuerda.
  // Con la raíz: tras reiniciar, el mismo número puede ser otro dispositivo. `peer`: el equipo de ese disco.
  const [explore, setExplore] = useState<{ id: number; root: string; path: string; peer?: string } | null>(() => {
    try { return JSON.parse(localStorage.getItem('explore') ?? 'null'); } catch { return null; }
  });
  const exploreRef = useRef(explore);
  // En Dispositivos, lo que se suelta no se copia: son carpetas de red que se registran.
  const pageRef = useRef(page);
  pageRef.current = page;
  const [sessions, setSessions] = useState<SessionView[]>([]);
  // El equipo emparejado en cuya página de Destinos se está (null: la de este). Se recuerda.
  const [peer, setPeer] = useState<string | null>(() => localStorage.getItem('peer'));
  useEffect(() => { if (peer) localStorage.setItem('peer', peer); else localStorage.removeItem('peer'); }, [peer]);
  const peers = network?.peers ?? [];
  const peerInfo = peers.find(p => p.id === peer);
  // Mientras no llega la lista de equipos, se da por bueno (así no parpadea la propia al abrir).
  const onPeer = page === 'targets' && peer != null && (network == null || peerInfo != null);
  const peerName = peerInfo?.name ?? 'el otro equipo';
  // Su foto, cada segundo, solo mientras se está en su página.
  const wanted = onPeer ? peer : null;
  const [peerError, setPeerError] = useState<string>();
  const loadPeer = useCallback(async () => {
    if (!wanted) return undefined;
    try {
      const snap = await peerApi(wanted).snapshot();
      setPeerError(undefined);
      return { peer: wanted, snap };
    } catch (e) {
      setPeerError(e instanceof Error ? e.message : String(e));
      throw e;
    }
  }, [wanted]);
  const [peerShot, peerOnline] = usePoll(loadPeer, 1000);
  const peerSnap = onPeer && peerShot?.peer === peer ? peerShot.snap : undefined;
  const lastSeq = useRef(0);

  // El registro, encadenado como la foto: nunca dos peticiones a la vez (con el mismo lastSeq,
  // las dos traerían las mismas líneas).
  useEffect(() => {
    let alive = true;
    let timer: number | undefined;
    const tick = async () => {
      try {
        const items = await api.events(lastSeq.current);
        if (alive && items.length > 0) {
          lastSeq.current = items[items.length - 1].seq;
          setFeed(prev => [...items.reverse(), ...prev].slice(0, 300));
        }
      } catch { /* el servidor aún no está */ }
      if (alive) timer = window.setTimeout(tick, 500);
    };
    void tick();
    return () => { alive = false; clearTimeout(timer); };
  }, []);

  // Los ajustes se piden hasta conseguirlos: al arrancar, el servidor puede no estar listo todavía.
  useEffect(() => {
    let alive = true;
    let timer: number | undefined;
    const load = () => api.settings()
      .then(s => { if (alive) setSettings(s); })
      .catch(() => { if (alive) timer = window.setTimeout(load, 1000); });
    void load();
    return () => { alive = false; clearTimeout(timer); };
  }, []);
  // La copia sin terminar de la vez anterior, también hasta conseguir respuesta del servidor.
  useEffect(() => {
    let alive = true;
    let timer: number | undefined;
    const load = () => api.recovery()
      .then(r => { if (alive) setRecovery(r); })
      .catch(() => { if (alive) timer = window.setTimeout(load, 1000); });
    void load();
    return () => { alive = false; clearTimeout(timer); };
  }, []);
  const loadSessions = useCallback(() => { api.sessions().then(setSessions).catch(() => { /* sin servidor aún */ }); }, []);
  useEffect(loadSessions, [loadSessions]);
  const afterRecovery = () => { setRecovery(undefined); loadSessions(); };
  useEffect(() => { onlyNextRef.current = onlyNext; }, [onlyNext]);
  useEffect(() => { modeRef.current = mode; }, [mode]);
  useEffect(() => {
    const keys = (e: KeyboardEvent) => { altRef.current = e.altKey; };
    const reset = () => { altRef.current = false; };
    window.addEventListener('keydown', keys);
    window.addEventListener('keyup', keys);
    window.addEventListener('blur', reset);
    return () => { window.removeEventListener('keydown', keys); window.removeEventListener('keyup', keys); window.removeEventListener('blur', reset); };
  }, []);
  useEffect(() => { localStorage.setItem('view', view); }, [view]);
  useEffect(() => { localStorage.setItem('filter', JSON.stringify(filter)); }, [filter]);
  useEffect(() => { localStorage.setItem('sort', JSON.stringify(sort)); }, [sort]);
  useEffect(() => { localStorage.setItem('manualOrder', JSON.stringify(manual)); }, [manual]);
  useEffect(() => { localStorage.setItem('page', page); }, [page]);
  useEffect(() => { localStorage.setItem('explore', JSON.stringify(explore)); exploreRef.current = explore; }, [explore]);

  const fail = useCallback((e: unknown) => {
    setError(e instanceof Error ? e.message : String(e));
    setTimeout(() => setError(undefined), 4000);
  }, []);

  // En tu página, solo lo que maneja esta app. En la de otro equipo, sus destinos; si este equipo le
  // está copiando a uno de sus discos, su ficha enseña esa copia (y sus acciones van a este equipo).
  // `local`: de cada id que se ve, el destino de este equipo que escribe en ese disco.
  const { targets, local } = useMemo(() => {
    const mine = snapshot?.targets ?? [];
    if (!onPeer) return { targets: mine.filter(t => !isRemoteTarget(t)), local: new Map<number, { id: number; busy: boolean }>() };
    const prefix = `agent:${peer!.replaceAll('-', '')}|`;
    const theirs = mine.filter(t => t.device?.id.startsWith(prefix));
    const local = new Map<number, { id: number; busy: boolean }>();
    const shown: TargetView[] = (peerSnap?.targets ?? []).map(t => {
      const l = theirs.find(x => x.device!.id === prefix + t.device?.id);
      if (!l) return t;
      local.set(t.id, { id: l.id, busy: busy(l) });
      return busy(l) ? { ...l, id: t.id, name: t.name, root: t.root, device: t.device } : t;
    });
    // Discos a los que este equipo copia y que allí no son destino (el interno, por ejemplo).
    for (const l of theirs)
      if (busy(l) && ![...local.values()].some(x => x.id === l.id)) {
        local.set(-l.id, { id: l.id, busy: true });
        shown.push({ ...l, id: -l.id, name: l.name.replace(` · ${peerName}`, '') });
      }
    return { targets: shown, local };
  }, [snapshot, onPeer, peer, peerSnap, peerName]);
  const readers = useMemo(() => (onPeer ? [] : snapshot?.readers ?? []), [snapshot, onPeer]);
  // Siempre hay un lector seleccionado (si hay alguno): el elegido o, si no, el primero. Va aparte de los destinos.
  const shared = readers.filter(r => !r.isIsolated);
  const readerSel = shared.find(r => r.id === pickedReader)?.id ?? shared[0]?.id ?? null;
  // Destinos que además son origen de una lectura: los marca el filtro «Lectores».
  const reading = useMemo(() => new Set(readers.filter(r => !r.isIsolated).flatMap(r => r.sourceOfTargetIds)), [readers]);
  const sorted = useMemo(() => sortTargets(targets, sort, manual), [targets, sort, manual]);
  const visible = sorted.filter(t =>
    matches(t, filter, reading) && (!query || t.name.toLowerCase().includes(query.toLowerCase())));

  // Coloca `ids` antes (o después) del destino `to` en el orden manual.
  const reorder = (ids: number[], to: number, after: boolean) => {
    const keyOf = (id: number) => { const t = targets.find(x => x.id === id); return t ? orderKey(t) : undefined; };
    const target = keyOf(to);
    const moving = ids.map(keyOf).filter((k): k is string => k != null);
    if (target == null || moving.length === 0) return;
    // Los que aún no tienen sitio guardado van al final, como se ven.
    const full = [...manual, ...sorted.map(orderKey).filter(k => !manual.includes(k))];
    setManual(moveInOrder(full, moving, target, after));
  };
  // Alt+↑/↓ y el menú: un paso arriba o abajo, o a un extremo, entre los que se ven.
  const nudge = (ids: number[], where: 'up' | 'down' | 'first' | 'last') => {
    const order = visible.map(t => t.id);
    const at = ids.map(id => order.indexOf(id)).filter(i => i >= 0);
    if (at.length === 0) return;
    const others = order.filter(id => !ids.includes(id));
    if (others.length === 0) return;
    if (where === 'first') reorder(ids, others[0], false);
    else if (where === 'last') reorder(ids, others[others.length - 1], true);
    else if (where === 'up') { const i = Math.min(...at); if (i > 0) reorder(ids, order[i - 1], false); }
    else { const j = Math.max(...at); if (j < order.length - 1) reorder(ids, order[j + 1], true); }
  };
  const nudgeRef = useRef(nudge);
  const sortRef = useRef(sort);
  useEffect(() => { nudgeRef.current = nudge; sortRef.current = sort; });
  const changeSort = (s: DeviceSort) => {
    // La primera vez en manual se parte del orden que se está viendo.
    if (s.key === 'manual' && manual.length === 0) setManual(sortTargets(targets, sort, []).map(orderKey));
    setSort(s);
  };
  const chosen = targets.filter(t => selection.includes(t.id));
  // Si ese destino ya no está (cancelado, o tras reiniciar), se ve la lista.
  const exploredTile = explore && (onPeer ? explore.peer === peer : !explore.peer)
    ? targets.find(t => t.id === explore.id && t.root === explore.root) : undefined;
  // En otro equipo, su disco se explora por el destino de este equipo que escribe en él: lo que se ve,
  // se crea, renombra o borra va por la red, y lo que se suelta dentro se copia allí.
  const exploredLocal = onPeer && exploredTile ? snapshot?.targets.find(t => t.id === local.get(exploredTile.id)?.id) : undefined;
  const explored = onPeer && !exploredLocal ? undefined : exploredTile;
  const explorerTarget = explored && exploredLocal
    ? { ...explored, id: exploredLocal.id, root: exploredLocal.root, isConnected: exploredLocal.isConnected } : explored;
  const explorePath = useCallback((path: string) => setExplore(e => (e ? { ...e, path } : e)), []);
  const closeExplorer = useCallback(() => setExplore(null), []);

  // Clic: uno solo. Cmd/Ctrl+clic: añade o quita. Mayús+clic: el rango desde el último.
  const select = (id: number, e: React.MouseEvent | React.KeyboardEvent) => {
    if (e.metaKey || e.ctrlKey) {
      setSelection(s => s.includes(id) ? s.filter(x => x !== id) : [...s, id]);
      setAnchor(id);
    } else if (e.shiftKey && anchor != null) {
      const ids = visible.map(t => t.id);
      const [a, b] = [ids.indexOf(anchor), ids.indexOf(id)].sort((x, y) => x - y);
      setSelection(a < 0 ? [id] : ids.slice(a, b + 1));
    } else {
      setSelection([id]);
      setAnchor(id);
    }
  };

  // Seleccionar arrastrando un rectángulo sobre la lista de destinos.
  const listRef = useRef<HTMLElement>(null);
  const marquee = useMarquee<number>({
    container: listRef,
    selector: '[data-id]',
    keyOf: el => Number(el.getAttribute('data-id')),
    current: () => selectionRef.current,
    onSelect: ids => setSelection(prev => (prev.length === ids.length && prev.every((x, i) => x === ids[i]) ? prev : ids)),
  });

  // Orden manual: con Alt (⌥) pulsada, arrastrar un destino lo coloca (con los seleccionados, si es uno de ellos).
  // Sin Alt, arrastrar es el rectángulo de selección de siempre. Ctrl no vale: ⌘/Ctrl+clic suma a la
  // selección, y en macOS Ctrl+clic es el clic derecho.
  const startReorder = (e: React.MouseEvent) => {
    const list = listRef.current;
    if (sort.key !== 'manual' || !list || e.button !== 0 || !e.altKey || e.metaKey || e.ctrlKey || e.shiftKey) return false;
    const target = e.target as Element;
    if (target.closest('input, textarea, select, button, a, [role="menu"], .menu')) return false;
    const row = target.closest('[data-id]');
    if (!row || !list.contains(row)) return false;
    const id = Number(row.getAttribute('data-id'));
    const ids = selectionRef.current.includes(id) ? selectionRef.current : [id];
    const start = { x: e.clientX, y: e.clientY };
    let dragging = false;
    let mark: Element | null = null;
    let after = false;
    const unmark = () => { mark?.removeAttribute('data-insert'); mark = null; };
    const onMove = (m: MouseEvent) => {
      if (!dragging) {
        if (Math.hypot(m.clientX - start.x, m.clientY - start.y) < 5) return;
        dragging = true;
        list.classList.add('reordering');
        ids.forEach(i => list.querySelector(`[data-id="${i}"]`)?.setAttribute('data-moving', ''));
      }
      // Cerca del borde, la lista se desplaza sola.
      const frame = list.getBoundingClientRect();
      if (m.clientY < frame.top + 28) list.scrollTop -= 10;
      else if (m.clientY > frame.bottom - 28) list.scrollTop += 10;
      const over = document.elementFromPoint(m.clientX, m.clientY)?.closest('[data-id]');
      if (!over || !list.contains(over)) return;
      const r = over.getBoundingClientRect();
      after = over.classList.contains('tile') ? m.clientX > r.left + r.width / 2 : m.clientY > r.top + r.height / 2;
      if (mark !== over) unmark();
      mark = over;
      over.setAttribute('data-insert', after ? 'after' : 'before');
    };
    const onUp = () => {
      window.removeEventListener('mousemove', onMove);
      const to = mark ? Number(mark.getAttribute('data-id')) : undefined;
      unmark();
      list.classList.remove('reordering');
      list.querySelectorAll('[data-moving]').forEach(x => x.removeAttribute('data-moving'));
      if (!dragging) return;
      // El clic que sigue al soltar no es una selección.
      window.addEventListener('click', ev => ev.stopPropagation(), { capture: true, once: true });
      if (to != null) reorder(ids, to, after);
    };
    window.addEventListener('mousemove', onMove);
    window.addEventListener('mouseup', onUp, { once: true });
    return true;
  };

  // Al soltar en la página de otro equipo: los destinos de este equipo que escriben en sus discos.
  // `explorer`: con el explorador de uno de sus discos abierto, el destino de este equipo que escribe en él.
  const peerDrop = useRef<{ name: string; explorer?: number; ids: (ids?: number[]) => number[] | null } | null>(null);
  peerDrop.current = !onPeer ? null : {
    name: peerName,
    explorer: exploredLocal?.id,
    ids: ids => {
      const wantedIds = ids ?? targets.map(t => t.id);
      const mapped = wantedIds.map(id => local.get(id)?.id);
      if (wantedIds.length === 0 || mapped.some(id => id == null)) return null;
      return mapped as number[];
    },
  };
  const visibleRef = useRef(visible);
  const targetsRef = useRef(targets);
  const selectionRef = useRef(selection);
  useEffect(() => { visibleRef.current = visible; targetsRef.current = targets; selectionRef.current = selection; });
  // Cómo quita el origen «Mover» (Configuración › General); la tirada lo lee al soltar.
  const moveRemovalRef = useRef<MoveRemoval>('recycle');
  moveRemovalRef.current = settings?.moveRemoval ?? 'recycle';

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      // En un campo de texto, las teclas son del campo (también Ctrl+A y Escape).
      const el = e.target as HTMLElement;
      if (['INPUT', 'TEXTAREA', 'SELECT'].includes(el.tagName) || el.isContentEditable) return;
      if (exploreRef.current && targetsRef.current.some(t => t.id === exploreRef.current?.id)) return;   // el explorador tiene su propio teclado
      if (e.key === 'Escape') { setSelection([]); setMenu(null); }
      if (e.altKey && (e.key === 'ArrowUp' || e.key === 'ArrowDown') && sortRef.current.key === 'manual' && selectionRef.current.length > 0) {
        e.preventDefault();
        nudgeRef.current(selectionRef.current, e.key === 'ArrowUp' ? 'up' : 'down');
      }
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'a') { e.preventDefault(); setSelection(visibleRef.current.map(t => t.id)); }
    };
    const close = () => setMenu(null);
    window.addEventListener('keydown', onKey);
    window.addEventListener('click', close);
    return () => { window.removeEventListener('keydown', onKey); window.removeEventListener('click', close); };
  }, []);

  // Con selección, todo va SOLO a la selección. Sin ella: sobre un destino, a ese; fuera, a todos.
  const dropTargets = (over: number | undefined, sel: number[]) =>
    sel.length > 0 ? sel : over == null ? undefined : [over];

  useEffect(() => {
    if (!('__TAURI_INTERNALS__' in window)) return;
    let unlisten: (() => void) | undefined;
    let cancelled = false;
    // Dónde está el cursor en la página. Tauri lo da en píxeles físicos en Windows, pero en macOS (wry)
    // ya viene en puntos: dividir ahí por la escala lo dejaba a la mitad y no acertaba con la fila.
    const ratio = isWindows ? window.devicePixelRatio || 1 : 1;
    const elementAt = (x: number, y: number) => document.elementFromPoint(x / ratio, y / ratio);
    const itemAt = (x: number, y: number) => {
      const id = elementAt(x, y)?.closest('[data-id]')?.getAttribute('data-id');
      return id ? Number(id) : undefined;
    };
    // En el explorador, la carpeta de la lista que está debajo del cursor (como en el Finder).
    const folderAt = (x: number, y: number) =>
      elementAt(x, y)?.closest('[data-folder]')?.getAttribute('data-folder') ?? undefined;
    // Las teclas pulsadas, preguntadas al sistema: al arrastrar desde fuera la página no las recibe.
    // Durante el arrastre se pregunta como mucho cada 150 ms (para pintar «quitar» en rojo).
    // El botón derecho se anota mientras se arrastra: al soltar ya está suelto y no se puede preguntar.
    let lastAsk = 0;
    let removing = false;
    let rightDrag = false;
    const askKeys = (now: boolean) => {
      if (!now && performance.now() - lastAsk < 150) return;
      lastAsk = performance.now();
      void modifiersNow().then(k => {
        removing = removeKey(k);
        if (k.right) rightDrag = true;
        setDrag(d => (d && !!d.remove !== removing ? { ...d, remove: removing } : d));
      });
    };
    // Hace una tirada: `at`, lo que había bajo el cursor al soltar; `m` y `only`, cómo (la próxima
    // tirada, o lo elegido en la ventanita del botón derecho). Los dos valen para una sola tirada.
    const drop = (paths: string[], keys: Keys, at: { over?: number; folder?: string }, m: DropMode, only: boolean) => {
      const done = () => {
        if (modeRef.current !== 'copy') setMode('copy');
        if (onlyNextRef.current) setOnlyNext(false);
      };
      // En la página de otro equipo: este equipo copia por la red a sus discos (solo copiar, de momento).
      const remote = peerDrop.current;
      if (remote) {
        if (removeKey(keys) || m !== 'copy') { fail(new Error(`En ${remote.name}, de momento solo se copia.`)); done(); return; }
        const into = exploreRef.current;
        if (into && remote.explorer != null) {
          api.copy(paths, [remote.explorer], only, 'copy', (at.folder ?? into.path) || undefined, true).catch(fail);
          done();
          return;
        }
        const ids = remote.ids(dropTargets(at.over, selectionRef.current));
        if (!ids) { fail(new Error(`Ese disco de ${remote.name} no está disponible desde este equipo.`)); return; }
        api.copy(paths, ids, only).catch(fail);
        done();
        return;
      }
      const into = exploreRef.current;
      const inExplorer = !!into && targetsRef.current.some(t => t.id === into.id && t.root === into.root);
      // ⌘/Ctrl al soltar: quitar del dispositivo lo que se tira (solo lo que es el mismo fichero), siempre confirmado.
      if (removeKey(keys)) {
        const ids = inExplorer ? [into!.id] : dropTargets(at.over, selectionRef.current);
        const folder = inExplorer ? (at.folder ?? into!.path) || undefined : undefined;
        api.removePreview(paths, ids, only, folder, inExplorer ? true : undefined)
          .then(plans => setRemoveAsk({ paths, ids, only, folder, explorer: inExplorer ? true : undefined, plans }))
          .catch(fail);
        done();
        return;
      }
      // En el explorador: a ese destino, dentro de la carpeta de la lista que estaba debajo o, si no, de la abierta.
      if (inExplorer) {
        const folder = at.folder ?? into!.path;
        const move = m === 'move' ? moveRemovalRef.current : undefined;
        api.copy(paths, [into!.id], only, m === 'move' ? 'copy' : m, folder || undefined, true, move).catch(fail);
        done();
        return;
      }
      const ids = dropTargets(at.over, selectionRef.current);
      if (!ids && !targetsRef.current.some(t => t.isConnected)) { fail(new Error('No hay destinos conectados.')); return; }
      if (m === 'copy') api.copy(paths, ids, only).catch(fail);
      // Mover: el origen se quita (papelera o borrado, según Configuración) cuando todos los destinos lo tienen completo.
      else if (m === 'move') api.copy(paths, ids, only, 'copy', undefined, undefined, moveRemovalRef.current).catch(fail);
      else {
        // Los modos que borran se confirman con lo que se hará; si no hay nada que borrar, van directos.
        api.copyPreview(paths, ids, only, m).then(plans => {
          if (plans.some(x => x.deleteCount > 0 || x.refused)) setSyncAsk({ paths, ids, only, mode: m, plans });
          else return api.copy(paths, ids, only, m);
        }).catch(fail);
      }
      done();
    };
    import('@tauri-apps/api/webview').then(async ({ getCurrentWebview }) => {
      const off = await getCurrentWebview().onDragDropEvent(async event => {
        const p = event.payload;
        if (pageRef.current === 'settings') {
          window.dispatchEvent(new CustomEvent(p.type === 'drop' ? 'xpress:share-drop' : 'xpress:share-drag',
            { detail: p.type === 'drop' ? p.paths : p.type !== 'leave' }));
          return;
        }
        if (p.type === 'enter' || p.type === 'over') {
          const over = itemAt(p.position.x, p.position.y);
          const folder = exploreRef.current ? folderAt(p.position.x, p.position.y) : undefined;
          setDrag(d => (d && d.over === over && d.folder === folder ? d : { over, folder, remove: removing }));
          askKeys(p.type === 'enter');
        }
        else if (p.type === 'leave') { setDrag(null); removing = false; rightDrag = false; }
        else if (p.type === 'drop') {
          setDrag(null);
          removing = false;
          const keys = await modifiersNow();
          const right = keys.right || rightDrag;
          rightDrag = false;
          // Lo que hay bajo el cursor se mira ya: la ventanita de después lo taparía.
          const at = { over: itemAt(p.position.x, p.position.y), folder: exploreRef.current ? folderAt(p.position.x, p.position.y) : undefined };
          // Con el botón derecho (sin la tecla de quitar), se elige qué hacer con esta tirada antes de hacerlo.
          if (right && !removeKey(keys)) {
            setDropAsk({
              x: p.position.x / ratio, y: p.position.y / ratio, count: p.paths.length,
              peer: peerDrop.current?.name, mode: modeRef.current, only: onlyNextRef.current,
              run: (mode, only) => drop(p.paths, keys, at, mode, only),
            });
            return;
          }
          drop(p.paths, keys, at, modeRef.current, onlyNextRef.current || keys.alt || altRef.current);
        }
      });
      if (cancelled) off(); else unlisten = off;
    });
    return () => { cancelled = true; unlisten?.(); };
  }, [fail]);

  // Cada acción va a quien hace el trabajo: este equipo, o el otro en su página (salvo la copia que
  // este equipo le está haciendo a ese disco, que se maneja aquí).
  const targetAction = (id: number, action: Exclude<Action, 'priorityDown'>, delta?: number) => {
    if (!onPeer) return api.targetAction(id, action, delta);
    const mine = local.get(id);
    return mine?.busy ? api.targetAction(mine.id, action, delta) : peerApi(peer!).targetAction(id, action, delta);
  };
  const run = (ids: number[], action: Action) =>
    Promise.all(ids.map(id => action === 'priorityDown' ? targetAction(id, 'priority', -1) : targetAction(id, action))).catch(fail);

  const act = (ids: number[], action: Action) => {
    setMenu(null);
    if (action === 'cancel') { setAsk({ ids }); return; }   // cancelar se confirma antes
    void run(ids, action);
  };

  const saveSettings = (change: Partial<AppSettings>) => {
    if (settings) setSettings({ ...settings, ...change });   // se ve al instante
    api.saveSettings(change).then(setSettings).catch(fail);
  };

  const dropIds = drag ? dropTargets(drag.over, selection) : undefined;
  const dropFolder = drag?.folder ?? explore?.path;
  const dropLabel = !drag ? '' : explored ? `Soltar: en ${dropFolder ? dropFolder.split(/[\\/]/).pop() : deviceName(explored)}`
    : dropIds == null ? 'Soltar: a todos los destinos'
    : dropIds.length === 1 ? `Soltar: solo a ${(n => n ? deviceName(n) : '')(targets.find(t => t.id === dropIds[0]))}`
    : `Soltar: a los ${dropIds.length} seleccionados`;
  const dropText = onlyNext ? `${dropLabel} · solo ficheros` : dropLabel;
  const badCount = feed.filter(f => f.level === 'bad').length;
  const newBad = page === 'log' ? 0 : Math.max(0, badCount - seenBad);
  const goTo = (p: Page) => { if (p === 'targets') { setPeer(null); setSelection([]); } setPage(p); if (p === 'log') { setSeenBad(badCount); loadSessions(); } };
  const allPaused = chosen.length > 0 && chosen.every(t => t.isPaused);
  const paused = (onPeer ? peerSnap?.paused : snapshot?.paused) ?? false;
  const maxPriority = 5;   // el servidor no deja pasar de aquí
  // Los botones del pie actúan sobre lo seleccionado; dentro del explorador, sobre ese dispositivo.
  const footSelection = page === 'targets' && explored ? [explored.id] : selection;
  const footChosen = targets.filter(t => footSelection.includes(t.id));
  const canRaise = footChosen.some(t => t.priority < maxPriority);
  const scope = footChosen.length === 0 ? 'todo' : footChosen.length === 1 ? deviceName(footChosen[0]) : `${footChosen.length} seleccionados`;

  const viewProps: ViewProps = {
    targets: visible, selection, dropIds,
    structureFor: t => {
      if (!settings) return undefined;
      const c = categoryOf(t.device?.kind);
      const s = structureOf(settings[c.key]);
      return { icon: s.icon, label: s.label, category: c.label };
    },
    onSelect: select,
    onExplore: id => {
      if (onPeer && !local.has(id)) { fail(new Error(`Ese disco de ${peerName} no está disponible desde este equipo.`)); return; }
      const t = targets.find(x => x.id === id);
      if (t) { setMenu(null); setExplore({ id, root: t.root, path: '', peer: onPeer ? peer! : undefined }); }
    },
    onReveal: id => (onPeer ? fail(new Error(`Un disco de ${peerName} no se abre en este equipo.`)) : api.reveal(id).catch(fail)),
    onMenu: (id, e) => {
      e.preventDefault();
      e.stopPropagation();
      if (!selection.includes(id)) { setSelection([id]); setAnchor(id); }
      setMenu({ x: Math.min(e.clientX, window.innerWidth - 190), y: Math.max(4, Math.min(e.clientY, window.innerHeight - 340)) });
    },
  };

  // La ayuda abre la página de la vista en la que se está.
  const docsPage = page === 'targets' ? (explore && explored ? 'app-explorador' : 'app-destinos')
    : page === 'config' ? 'app-ajustes' : 'app-hoy';

  return (
    <div className="window">
      <nav className="rail" aria-label="Secciones">
        <button className={page === 'targets' && !onPeer ? 'on' : ''} data-tip="Destinos" data-tip-right="" aria-label="Destinos" onClick={() => goTo('targets')}><Icon name="stack" size={17} /></button>
        {/* Cada equipo emparejado: su página de Destinos, como si se estuviera en él. */}
        {peers.map(p => (
          <button key={p.id} className={`peer${onPeer && peer === p.id ? ' on' : ''}${p.online ? '' : ' away'}`}
            data-tip={p.online ? p.name : `${p.name} · sin conexión`} data-tip-right="" aria-label={`Destinos de ${p.name}`}
            onClick={() => { if (peer !== p.id) setSelection([]); setPeer(p.id); setPage('targets'); }}><Icon name="computer" size={17} /></button>
        ))}
        <button className={page === 'today' ? 'on' : ''} data-tip="Hoy" data-tip-right="" aria-label="Hoy" onClick={() => goTo('today')}><Icon name="chart" size={17} /></button>
        <span className="grow" />
        {!online && <span className="offline" data-tip="Sin conexión con el engine" data-tip-right="" />}
        <button className={page === 'log' ? 'on' : ''} data-tip="Registro" data-tip-right="" aria-label="Registro" onClick={() => goTo('log')}>
          <Icon name="history" size={17} />
          {newBad > 0 && <span className="badge">{newBad}</span>}
        </button>
        <button className={page === 'settings' ? 'on' : ''} data-tip="Dispositivos" data-tip-right="" aria-label="Dispositivos" onClick={() => goTo('settings')}><Icon name="devices" size={17} /></button>
        <button className={page === 'network' ? 'on' : ''} data-tip="Red" data-tip-right="" aria-label="Red" onClick={() => goTo('network')}><Icon name="net" size={17} /></button>
        <button data-tip="Ayuda" data-tip-right="" aria-label="Ayuda" onClick={() => api.openDocs(docsPage).catch(fail)}><Icon name="book" size={17} /></button>
        <button className={page === 'config' ? 'on' : ''} data-tip="Configuración" data-tip-right="" aria-label="Configuración" onClick={() => goTo('config')}><Icon name="gear" size={17} /></button>
      </nav>

      <div className={`main${drag?.remove ? ' removing' : ''}`}>
        {drag?.remove && <div className="removehint"><Icon name="trash" size={13} />Soltar para quitar del dispositivo lo que es el mismo fichero</div>}
        <div className="rslot">{recovery && <RecoveryBar recovery={recovery} onDone={afterRecovery} fail={fail} />}</div>
        {page === 'targets' && explore && explored && (
          <ExplorerView target={explorerTarget!} path={explore.path} onPath={explorePath} onBack={closeExplorer} fail={fail} dropping={!!drag} dropFolder={drag?.folder}
            canDelete={devices?.find(d => d.targetId === explorerTarget!.id)?.canDelete ?? true}
            device={<DetailedList {...viewProps} targets={[explored]} dropIds={undefined} onExplore={closeExplorer} />} />
        )}
        {page === 'targets' && !(explore && explored) && <>
          <header className="counters">
            <FilterSelect targets={targets} readers={readers.filter(r => !r.isIsolated).length} reading={reading} value={filter} onChange={setFilter} />
            <SortSelect value={sort} onChange={changeSort} />
            {/* Abierta, la búsqueda ocupa todo el hueco hasta el filtro. */}
            {!(searching || query) && <span className="grow" />}
            {searching || query
              ? <div className="search open"><Icon name="search" size={13} />
                  <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} autoFocus placeholder="Buscar" value={query} onChange={e => setQuery(e.target.value)}
                    onBlur={() => setSearching(false)} onKeyDown={e => e.key === 'Escape' && (setQuery(''), setSearching(false))} aria-label="Buscar destino" />
                  {query && <button className="clear" aria-label="Borrar la búsqueda" data-tip="Borrar la búsqueda" onMouseDown={e => e.preventDefault()}
                    onClick={() => { setQuery(''); setSearching(false); }}><Icon name="x" size={13} /></button>}</div>
              : <button className="ib" data-tip="Buscar" aria-label="Buscar" onClick={() => setSearching(true)}><Icon name="search" size={15} /></button>}
            <ModeButton value={mode} onChange={setMode} />
            <button className={`ib only${onlyNext ? ' on' : ''}`} aria-pressed={onlyNext} aria-label="Solo ficheros en la próxima tirada"
              data-tip={onlyNext ? 'La próxima tirada irá suelta (solo ficheros)' : `Solo ficheros en la próxima tirada\n(también con ${altName} pulsada al soltar)\n${removeName} al soltar: quitar del dispositivo lo tirado`}
              data-tip-end="" onClick={() => setOnlyNext(o => !o)}><Icon name="file" size={15} /></button>
            <ViewButton value={view} onChange={setView} />
          </header>

          <main className="list" ref={listRef} onMouseDown={e => { if (!startReorder(e)) marquee.onMouseDown(e); }} onClick={e => e.target === e.currentTarget && setSelection([])}>
            <Marquee box={marquee.box} />
            {(isEmptyFilter(filter) || filter.readers) && <ReaderList readers={readers} targets={targets} devices={devices ?? []} selected={readerSel} onSelect={setReaderSel} fail={fail} />}
            {onPeer && <div className="lhead"><Icon name="computer" size={12} />Destinos de {peerName}<span>{visible.length}</span></div>}
            {onPeer && !peerOnline && (
              <div className="blank"><Icon name="computer" size={22} />
                <b>{peerError && !peerError.endsWith('no responde') && !peerError.startsWith('Failed') ? peerError : `${peerName} no responde`}</b>
                <span>{peerError?.includes('versión anterior') ? 'Cuando tenga la última versión, sus destinos salen aquí.' : '¿Está su app abierta y en la misma red?'}</span>
              </div>
            )}
            {!onPeer && (isEmptyFilter(filter) || filter.readers) && readers.some(r => !r.isIsolated) && visible.length > 0 && (
              <div className="lhead"><Icon name="devices" size={12} />Destinos<span>{visible.length}</span></div>
            )}
            {view === 'detailed' && <DetailedList {...viewProps} />}
            {view === 'compact' && <CompactList {...viewProps} />}
            {view === 'tiles' && <TileGrid {...viewProps} />}
            {targets.length > 0 && visible.length === 0 && !query && (
              <div className="blank"><Icon name="filter" size={22} />
                <b>Ningún destino con este filtro</b>
                <button className="link" style={{ pointerEvents: 'auto' }} onClick={() => setFilter(noFilter)}>Quitar filtro</button>
              </div>
            )}
            {onPeer && peerOnline && peerSnap && targets.length === 0 && (
              <div className="blank"><Icon name="computer" size={22} />
                <b>{peerName} no tiene destinos</b>
                <span>Cuando conecte una memoria o un disco, aparece aquí.</span>
              </div>
            )}
            {!onPeer && targets.length === 0 && (
              <div className="blank"><Icon name="drag" size={22} />
                <b>Conecta una memoria o un disco</b>
                <span>Aparece aquí solo. Después arrastra ficheros o carpetas desde el Finder.</span>
              </div>
            )}
          </main>
        </>}
        {page === 'today' && <TodayView />}
        {page === 'log' && <main className="list"><LogView feed={feed} sessions={sessions} onSessionsChange={loadSessions} fail={fail} /></main>}
        {page === 'config' && <main className="list"><ConfigView settings={settings} onSave={saveSettings} snapshot={snapshot} /></main>}
        {page === 'settings' && <main className="list"><SettingsView devices={(devices ?? []).filter(d => !isRemote(d))} fail={fail} /></main>}
        {page === 'network' && <main className="list"><NetworkView devices={devices ?? []} fail={fail} /></main>}

        <footer className="actions">
          <div className="meters">
            <RamMeter snapshot={snapshot} kind="system" />
            <RamMeter snapshot={snapshot} kind="copy" />
          </div>
          <div className="arow">
            {/* Los mismos iconos siempre: con selección actúan solo sobre ella; sin selección, pausar y continuar van a todos. */}
            {/* Pausa general: un solo botón, cambia de icono. Pausar solo lo seleccionado va en el clic derecho. */}
            <button className={`ib${paused ? ' paused' : ''}`} aria-pressed={paused} aria-label={paused ? 'Continuar todo' : 'Pausar todo'}
              data-tip={paused ? 'Continuar todo\n(los pausados a mano siguen en pausa)' : 'Pausar todo el trabajo'} data-tip-up=""
              onClick={() => { const to = onPeer ? peerApi(peer!) : api; (paused ? to.resume() : to.pause()).catch(fail); }}><Icon name={paused ? 'play' : 'pause'} size={15} /></button>
            <button className="ib" disabled={!canRaise} data-tip={!footChosen.length ? 'Subir prioridad (selecciona antes)' : !canRaise ? `Prioridad al máximo (${maxPriority})` : `Subir prioridad: ${scope}\nSu lector lo atiende antes (clic derecho para bajarla o quitarla)`} data-tip-up=""
              aria-label="Subir prioridad" onClick={() => act(footChosen.filter(t => t.priority < maxPriority).map(t => t.id), 'priority')}><Icon name="up" size={15} /></button>
            <button className="ib danger" disabled={!footChosen.length} data-tip={footChosen.length ? `Cancelar lo pendiente: ${scope}` : 'Cancelar (selecciona antes)'} data-tip-up=""
              aria-label="Cancelar" onClick={() => act(footSelection, 'cancel')}><Icon name="x" size={15} /></button>
            {!onPeer && <CloneButton targets={targets} selection={footSelection} open={cloneOpen} onOpen={setCloneOpen}
              onClone={from => api.clone(from, footSelection).catch(fail)} />}
            <span className="asep" />
            {!onPeer && <ReaderButtons reader={readers.find(r => r.id === readerSel && !r.isIsolated)} devices={devices ?? []} fail={fail} />}
            <span className="grow" />
            <StructureButtons settings={settings} onChange={(key, mode) => saveSettings({ [key]: mode })} />
          </div>
        </footer>
      </div>

      {menu && chosen.length > 0 && (
        <div className="menu" style={{ left: menu.x, top: menu.y }} role="menu" onClick={e => e.stopPropagation()}>
          <button role="menuitem" onClick={() => act(selection, allPaused ? 'resume' : 'pause')}><Icon name={allPaused ? 'play' : 'pause'} size={13} />{allPaused ? 'Continuar' : 'Pausar'}</button>
          {chosen.some(t => t.priority < maxPriority) && <button role="menuitem" onClick={() => act(chosen.filter(t => t.priority < maxPriority).map(t => t.id), 'priority')}><Icon name="up" size={13} />Subir prioridad</button>}
          {chosen.some(t => t.priority > 0) && <>
            <button role="menuitem" onClick={() => act(chosen.filter(t => t.priority > 0).map(t => t.id), 'priorityDown')}><Icon name="down" size={13} />Bajar prioridad</button>
            <button role="menuitem" onClick={() => act(chosen.filter(t => t.priority > 0).map(t => t.id), 'unpriority')}><Icon name="x" size={13} />Quitar prioridad</button>
          </>}
          {sort.key === 'manual' && visible.length > chosen.length && <>
            <button role="menuitem" onClick={() => { nudge(selection, 'first'); setMenu(null); }}><Icon name="up" size={13} />Mover al principio</button>
            <button role="menuitem" onClick={() => { nudge(selection, 'last'); setMenu(null); }}><Icon name="down" size={13} />Mover al final</button>
          </>}
          {chosen.length === 1 && <button role="menuitem" disabled={onPeer} data-tip={onPeer ? `Un disco de ${peerName} no se abre en este equipo` : undefined}
            onClick={() => { api.targetAction(chosen[0].id, 'open').catch(fail); setMenu(null); }}><Icon name="folder" size={13} />Abrir carpeta</button>}
          {!onPeer && chosen.length === 1 && chosen[0].device && <button role="menuitem" onClick={() => { setAliasFor(chosen[0].device!); setMenu(null); }}>
            <Icon name="edit" size={13} />{chosen[0].alias ? 'Cambiar alias…' : 'Poner alias…'}</button>}
          {!onPeer && chosen.length === 1 && chosen[0].device && <><hr /><KindMenuItems device={chosen[0].device} onDone={() => setMenu(null)} fail={fail} /></>}
          <button role="menuitem" disabled={onPeer} data-tip={onPeer ? 'Llega en el siguiente paso' : undefined}
            onClick={() => { setMenu(null); setCloneOpen(true); }}><Icon name="clone" size={13} />Clonar lista desde…</button>
          {chosen.some(t => t.filesFailed > 0) && <button role="menuitem" onClick={() => act(chosen.filter(t => t.filesFailed > 0).map(t => t.id), 'retry')}><Icon name="retry" size={13} />Copiar ficheros con errores</button>}
          <hr />
          <button role="menuitem" className="danger" onClick={() => act(selection, 'cancel')}><Icon name="x" size={13} />Cancelar{chosen.length > 1 ? ` (${chosen.length})` : ''}</button>
        </div>
      )}

      {aliasFor && <AliasDialog device={aliasFor} onDone={() => setAliasFor(null)} fail={fail} />}

      {drag && (
        <div className={`overlay${dropIds == null && !explored ? ' all' : ''}`}>
          <div><Icon name="drag" size={15} />{dropText}</div>
        </div>
      )}
      {error && <div className="banner" role="alert">{error}</div>}
      {removeAsk && (() => {
        const plans = removeAsk.plans;
        const total = plans.filter(x => !x.refused).reduce((n, x) => n + x.removeCount, 0);
        const lines = plans.map(x => x.refused
          ? `${x.name}: no se toca. ${x.refused}`
          : [`${x.name}: se quitan ${x.removeCount} fichero${x.removeCount === 1 ? '' : 's'} (${formatBytes(x.removeBytes)})`,
            x.differentCount > 0 ? `${x.differentCount} distinto${x.differentCount === 1 ? '' : 's'} se deja${x.differentCount === 1 ? '' : 'n'}` : '',
            x.missing > 0 ? `${x.missing} no está${x.missing === 1 ? '' : 'n'}` : ''].filter(Boolean).join(', '));
        const different = plans.flatMap(x => x.different.map(d => `${x.name}: ${d}`));
        const done = () => setRemoveAsk(null);
        return total === 0 ? (
          <Confirm info text="No hay nada que quitar" yes="Entendido"
            detail={`${lines.join('\n')}\nSolo se quita un fichero si es el mismo que se tira (mismo tamaño y fecha).`}
            list={different.length > 0 ? different : undefined} onYes={done} onNo={done} />
        ) : (
          <Confirm
            text={`¿Quitar del dispositivo lo tirado? (${total} fichero${total === 1 ? '' : 's'})`}
            detail={`${lines.join('\n')}\nSolo lo que es el mismo fichero que se tira; lo distinto se deja. Las carpetas que se queden vacías, también se quitan. No se puede deshacer.`}
            list={different.length > 0 ? different : undefined}
            yes="Quitar"
            onYes={() => { api.remove(removeAsk.paths, removeAsk.ids, removeAsk.only, removeAsk.folder, removeAsk.explorer).catch(fail); done(); }}
            onNo={done} />
        );
      })()}

      {dropAsk && <DropChoice ask={dropAsk} onClose={closeDropAsk} />}
      {syncAsk && (() => {
        const verb = { copy: 'Copiar', differences: 'Eliminar diferencias', mirror: 'Espejo', sync: 'Sincronizar' }[syncAsk.mode];
        const lines = syncAsk.plans.map(x => x.refused
          ? `${x.name}: no se toca. ${x.refused}`
          : [`${x.name}: se borrarán ${x.deleteCount} fichero${x.deleteCount === 1 ? '' : 's'} (${formatBytes(x.deleteBytes)})`,
            x.moveCount > 0 ? `se moverán ${x.moveCount}` : '',
            syncAsk.mode !== 'differences' ? `se copiarán ${x.copyCount} (${formatBytes(x.copyBytes)})` : ''].filter(Boolean).join(', '));
        const go = syncAsk.plans.some(x => !x.refused);
        const done = () => setSyncAsk(null);
        return (
          <Confirm
            text={`${verb}: ¿borrar lo que no está en lo tirado?`}
            detail={`${lines.join('\n')}\nSolo dentro de la carpeta de lo tirado. Borrar no se puede deshacer.`}
            yes={go ? 'Hacer' : 'Entendido'}
            onYes={() => { if (go) api.copy(syncAsk.paths, syncAsk.ids, syncAsk.only, syncAsk.mode).catch(fail); done(); }}
            onNo={done} />
        );
      })()}

      {ask && (() => {
        const names = targets.filter(t => ask.ids.includes(t.id)).map(deviceName);
        return (
          <Confirm
            text={ask.ids.length === 1 ? `¿Cancelar lo pendiente de ${names[0] ?? 'este destino'}?` : `¿Cancelar lo pendiente de ${ask.ids.length} destinos?`}
            detail={`Lo que ya se copió se queda en el dispositivo; lo que falta no se copiará.${ask.ids.length > 1 ? ` (${names.join(', ')})` : ''}`}
            yes="Cancelar la copia"
            onYes={() => { void run(ask.ids, 'cancel'); setAsk(null); }}
            onNo={() => setAsk(null)} />
        );
      })()}
      <Tooltip />
    </div>
  );
}

function RamMeter({ snapshot, kind }: { snapshot?: Snapshot; kind: 'system' | 'copy' }) {
  const total = snapshot?.systemRamTotal ?? 0;

  if (kind === 'copy') {
    const cap = snapshot?.sharedRamCapacity ?? 0;
    const inUse = snapshot?.sharedRamInUse ?? 0;
    const used = cap > 0 ? Math.min(100, (inUse / cap) * 100) : 0;
    const tip = snapshot
      ? [
          snapshot.sharedRamAuto ? 'Techo de la copia (automático)' : 'Techo de la copia',
          `Reservado\t${formatBytes(cap)}`,
          `En uso\t${formatBytes(inUse)} (${Math.round(used)}%)`,
          `Búferes libres\t${formatBytes(snapshot.sharedRamRetained)}`,
          'Proceso',
          `Working set\t${formatBytes(snapshot.process.workingSet)}`,
          `Privada\t${formatBytes(snapshot.process.privateBytes)}`,
          `Heap tras GC\t${formatBytes(snapshot.process.gcHeap)}`,
          `Comprometida\t${formatBytes(snapshot.process.committed)}`,
        ].join('\n')
      : '';
    // La mitad derecha del pie: cuánto del total reservado para la copia está en uso.
    return (
      <div className="overall" data-tip={tip} data-tip-up="" role="meter" aria-label="RAM reservada para la copia"
        aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(used)}>
        <i style={{ width: `${used}%`, background: 'var(--accent)' }} />
      </div>
    );
  }

  const free = snapshot?.systemRamAvailable;
  const used = free != null && total > 0 ? Math.min(100, (1 - free / total) * 100) : 0;
  const tone = free == null ? 'var(--mute)' : used > 90 ? 'var(--bad)' : used > 75 ? 'var(--warn)' : 'var(--ok)';
  const tip = !snapshot
    ? ''
    : [
        'RAM del sistema',
        `Total\t${formatBytes(total)}`,
        free != null ? `Libre\t${formatBytes(free)}` : null,
        free != null ? `En uso\t${formatBytes(total - free)} (${Math.round(used)}%)` : null,
      ].filter((line): line is string => line != null).join('\n');
  // La mitad izquierda del pie: lo ocupado de la RAM del sistema.
  return (
    <div className="overall" data-tip={tip} data-tip-up="" role="meter" aria-label="RAM del sistema en uso"
      aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(used)}>
      <i style={{ width: `${used}%`, background: tone }} />
    </div>
  );
}
