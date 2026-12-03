import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { api, formatBytes, formatRam, formatEta, formatSpeed, type Device, type FeedItem, type Snapshot, type TargetState, type TargetView } from './api';
import { Icon } from './icons';

const stateLabel: Record<TargetState, string> = {
  copy: 'Copiando', off: 'Desconectado', done: 'Terminado', paused: 'En pausa', queued: 'En cola', idle: 'Libre',
};
const stateColor: Record<TargetState, string> = {
  copy: 'var(--accent)', off: 'var(--bad)', done: 'var(--ok)', paused: 'var(--warn)', queued: 'var(--info)', idle: 'var(--mute)',
};
const filters: TargetState[] = ['copy', 'queued', 'paused', 'off', 'done'];

function usePoll<T>(load: () => Promise<T>, ms: number): [T | undefined, boolean] {
  const [value, setValue] = useState<T>();
  const [online, setOnline] = useState(true);
  useEffect(() => {
    let alive = true;
    const tick = async () => {
      try { const v = await load(); if (alive) { setValue(v); setOnline(true); } }
      catch { if (alive) setOnline(false); }
    };
    void tick();
    const id = setInterval(tick, ms);
    return () => { alive = false; clearInterval(id); };
  }, [load, ms]);
  return [value, online];
}

function subtitle(t: TargetView): string {
  const mode = t.mode === 'shared' ? 'Compartido' : 'Aislado';
  if (t.state === 'off') return `${mode} · Desconectado: su trabajo espera`;
  if (t.state === 'paused') return `${mode} · En pausa`;
  if (t.now.length > 0) return `${mode} · ${t.now.map(n => n.name).join(', ')}`;
  if (t.state === 'queued') return `${mode} · En cola: ${t.filesTotal - t.filesDone} ficheros`;
  if (t.state === 'done') return `${mode} · Terminado${t.filesSkipped ? ` · ${t.filesSkipped} ya estaban` : ''}${t.filesRecopied ? ` · ${t.filesRecopied} recopiados` : ''}${t.filesFailed ? ` · ${t.filesFailed} fallaron` : ''}`;
  return `${mode} · Sin trabajo`;
}

type Action = 'pause' | 'resume' | 'cancel' | 'priority';

export default function App() {
  const [snapshot, online] = usePoll<Snapshot>(api.snapshot, 400);
  const [devices] = usePoll<Device[]>(api.devices, 1500);
  const [feed, setFeed] = useState<FeedItem[]>([]);
  const [logOpen, setLogOpen] = useState(false);
  const [seenBad, setSeenBad] = useState(0);
  const [selection, setSelection] = useState<number[]>([]);
  const [anchor, setAnchor] = useState<number>();
  const [filter, setFilter] = useState<TargetState>();
  const [query, setQuery] = useState('');
  const [dense, setDense] = useState(false);
  const [folder, setFolder] = useState('');
  const [drag, setDrag] = useState<{ over?: number } | null>(null);
  const [error, setError] = useState<string>();
  const lastSeq = useRef(0);

  // Registro: pide solo lo nuevo.
  useEffect(() => {
    const id = setInterval(async () => {
      try {
        const items = await api.events(lastSeq.current);
        if (items.length === 0) return;
        lastSeq.current = items[items.length - 1].seq;
        setFeed(prev => [...items.reverse(), ...prev].slice(0, 200));
      } catch { /* el servidor aún no está */ }
    }, 500);
    return () => clearInterval(id);
  }, []);

  useEffect(() => { api.settings().then(s => setFolder(s.folder)).catch(() => {}); }, []);

  const fail = useCallback((e: unknown) => {
    setError(e instanceof Error ? e.message : String(e));
    setTimeout(() => setError(undefined), 4000);
  }, []);

  const targets = useMemo(() => snapshot?.targets ?? [], [snapshot]);
  const visible = targets.filter(t =>
    (!filter || t.state === filter) && (!query || t.name.toLowerCase().includes(query.toLowerCase())));
  const chosen = targets.filter(t => selection.includes(t.id));
  const current = chosen.length === 1 ? chosen[0] : undefined;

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

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.target as HTMLElement).tagName === 'INPUT') return;
      if (e.key === 'Escape') setSelection([]);
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'a') { e.preventDefault(); setSelection(visibleRef.current.map(t => t.id)); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  // Con selección, todo va SOLO a la selección, se suelte donde se suelte.
  // Sin selección: sobre una fila, solo a esa; fuera de las filas, a todos.
  const dropTargets = (over: number | undefined, sel: number[]) =>
    sel.length > 0 ? sel : over == null ? undefined : [over];

  const visibleRef = useRef(visible);
  const targetsRef = useRef(targets);
  const selectionRef = useRef(selection);
  useEffect(() => { visibleRef.current = visible; targetsRef.current = targets; selectionRef.current = selection; });

  // Arrastrar desde el Finder: Tauri da las rutas reales y la posición del puntero.
  useEffect(() => {
    if (!('__TAURI_INTERNALS__' in window)) return;
    let unlisten: (() => void) | undefined;
    let cancelled = false;
    const rowAt = (x: number, y: number) => {
      const ratio = window.devicePixelRatio || 1;
      const el = document.elementFromPoint(x / ratio, y / ratio);
      const id = el?.closest('tr[data-id]')?.getAttribute('data-id');
      return id ? Number(id) : undefined;
    };
    import('@tauri-apps/api/webview').then(async ({ getCurrentWebview }) => {
      const off = await getCurrentWebview().onDragDropEvent(event => {
        const p = event.payload;
        if (p.type === 'enter' || p.type === 'over') setDrag({ over: rowAt(p.position.x, p.position.y) });
        else if (p.type === 'leave') setDrag(null);
        else if (p.type === 'drop') {
          setDrag(null);
          const ids = dropTargets(rowAt(p.position.x, p.position.y), selectionRef.current);
          if (!ids && !targetsRef.current.some(t => t.isConnected)) { fail(new Error('No hay destinos conectados.')); return; }
          api.copy(p.paths, ids).catch(fail);
        }
      });
      if (cancelled) off(); else unlisten = off;
    });
    return () => { cancelled = true; unlisten?.(); };
  }, [fail]);

  const activate = (d: Device) => api.addTarget(d.root).then(r => setSelection([r.id])).catch(fail);

  const act = (ids: number[], action: Action) => {
    if (action === 'cancel' && !confirm(ids.length === 1
      ? '¿Cancelar todo lo pendiente de este destino?'
      : `¿Cancelar todo lo pendiente de estos ${ids.length} destinos?`)) return;
    Promise.all(ids.map(id => api.targetAction(id, action))).catch(fail);
  };

  const saveFolder = () => api.saveSettings(folder).catch(fail);

  const dropIds = drag ? dropTargets(drag.over, selection) : undefined;
  const dropLabel = !drag ? '' : dropIds == null ? 'Soltar: a todos los destinos conectados'
    : dropIds.length === 1 ? `Soltar: solo a ${targets.find(t => t.id === dropIds[0])?.name}`
    : `Soltar: a los ${dropIds.length} seleccionados`;
  const dropAll = drag != null && dropIds == null;
  const badCount = feed.filter(f => f.level === 'bad').length;
  const newBad = Math.max(0, badCount - seenBad);
  const toggleLog = () => { setLogOpen(o => !o); setSeenBad(badCount); };

  return (
    <div className={`window${logOpen ? ' log-open' : ''}`}>
      <header className="bar">
        <span className="app">Xpress Copy</span>
        <button className="tb" onClick={() => api.pauseAll().catch(fail)} disabled={targets.length === 0}><Icon name="pause" size={14} /><span>Pausar todo</span></button>
        <button className="tb" onClick={() => api.resumeAll().catch(fail)} disabled={targets.length === 0}><Icon name="play" size={14} /><span>Continuar todo</span></button>
        <span className="sep session" />
        <span className="stat session">Sesión <b>{formatBytes(snapshot?.sessionBytes ?? 0)}</b> · <b>{snapshot?.sessionFiles ?? 0}</b> ficheros</span>
        <span className="sep" />
        <RamMeter snapshot={snapshot} />
        <div className="search"><Icon name="search" size={14} /><input placeholder="Buscar" value={query} onChange={e => setQuery(e.target.value)} aria-label="Buscar destino" /></div>
        <div className="dens" role="group" aria-label="Densidad">
          <button aria-pressed={!dense} onClick={() => setDense(false)}>Normal</button>
          <button aria-pressed={dense} onClick={() => setDense(true)}>Compacta</button>
        </div>
      </header>

      <div className="body">
        <nav className="side" aria-label="Dispositivos y filtros">
          <div>
            <h2>Dispositivos conectados</h2>
            {(devices ?? []).map(d => (
              <div className="dev" key={d.root} title={d.root}>
                <Icon name={d.isSystem || d.totalBytes >= 300e9 ? 'disk' : 'usb'} size={15} />
                <div className="info"><span>{d.name}</span><small>{formatBytes(d.freeBytes)} libres{d.isSystem ? ' · carpeta personal' : ` · ${d.format}`}</small></div>
                <button className="switch" role="switch" aria-checked={d.targetId != null} aria-label={`Usar ${d.name} como destino`}
                  disabled={d.targetId != null} title={d.targetId != null ? 'Es destino' : 'Usar como destino'}
                  onClick={() => activate(d)} />
              </div>
            ))}
            <label className="field">Carpeta dentro de cada dispositivo
              <input value={folder} onChange={e => setFolder(e.target.value)} onBlur={saveFolder}
                onKeyDown={e => e.key === 'Enter' && (e.target as HTMLInputElement).blur()} />
            </label>
          </div>
          <div>
            <h2>Destinos</h2>
            <button className={filter ? 'f' : 'f on'} onClick={() => setFilter(undefined)}><Icon name="panel" size={15} />Todos<span className="n">{targets.length}</span></button>
            {filters.map(s => (
              <button key={s} className={filter === s ? 'f on' : 'f'} onClick={() => setFilter(filter === s ? undefined : s)}>
                <span className="dot" style={{ background: stateColor[s] }} />{stateLabel[s]}
                <span className="n">{targets.filter(t => t.state === s).length}</span>
              </button>
            ))}
          </div>
          <div>
            <h2>Leyendo ahora</h2>
            {(snapshot?.readers ?? []).length === 0 && <div className="empty">Ningún lector</div>}
            {(snapshot?.readers ?? []).map(r => <div className="reader" key={r}><i />{r === '/' ? 'Disco del sistema' : r}</div>)}
          </div>
        </nav>

        <main className="list" onClick={e => e.target === e.currentTarget && setSelection([])}>
          <table className={dense ? 'dense' : ''} aria-label="Destinos" aria-multiselectable="true">
            <colgroup><col style={{ width: 118 }} /><col /><col style={{ width: 160 }} /><col style={{ width: 90 }} /><col style={{ width: 68 }} /><col style={{ width: 76 }} /></colgroup>
            <thead><tr><th>Estado</th><th>Destino</th><th>Progreso</th><th className="r">Media</th><th className="r">Quedan</th><th className="r">Ficheros</th></tr></thead>
            <tbody>
              {visible.map(t => (
                <tr key={t.id} data-id={t.id} tabIndex={0} aria-selected={selection.includes(t.id)}
                  className={`${selection.includes(t.id) ? 'sel' : ''}${dropIds?.includes(t.id) ? ' drop' : ''}`}
                  onClick={e => select(t.id, e)} onKeyDown={e => (e.key === 'Enter' || e.key === ' ') && (e.preventDefault(), select(t.id, e))}>
                  <td><span className="st"><span className="dot" style={{ background: stateColor[t.state] }} />{stateLabel[t.state]}</span></td>
                  <td><div className="devc"><Icon name={t.mode === 'isolated' ? 'usb' : 'disk'} size={16} />
                    <span>{t.name}<small>{dropIds?.includes(t.id) ? 'Soltar aquí' : subtitle(t)}</small></span></div></td>
                  <td><div className="prog"><div className="track" style={{ ['--p' as string]: `${t.percent}%`, ['--c' as string]: stateColor[t.state] }}><i /></div>
                    <b>{t.bytesTotal > 0 ? `${Math.floor(t.percent)}%` : ''}</b></div></td>
                  <td className="r">{formatSpeed(t.speed)}</td>
                  <td className="r">{t.state === 'copy' ? formatEta(t.etaSeconds) : '—'}</td>
                  <td className="r">{t.filesTotal ? `${t.filesDone}/${t.filesTotal}` : '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {targets.length === 0 && (
            <div className="blank"><Icon name="drag" size={28} />
              <b>Conecta una memoria o un disco</b>
              <span>Aparecerá aquí solo. Después arrastra ficheros o carpetas desde el Finder.</span>
            </div>
          )}
        </main>

        <aside className="insp" aria-label="Detalle">
          {current ? (
            <>
              <h2><Icon name={current.mode === 'isolated' ? 'usb' : 'disk'} size={18} /><span>{current.name}</span></h2>
              <div className="sub">{current.root} · {current.mode === 'shared' ? 'compartido' : 'aislado'}</div>
              <div className="bigbar"><i style={{ width: `${current.percent}%`, background: stateColor[current.state] }} /></div>
              <dl>
                <dt>Estado</dt><dd>{stateLabel[current.state]}</dd>
                <dt>Progreso</dt><dd>{current.percent.toFixed(1)}% · {formatBytes(current.bytesDone)} de {formatBytes(current.bytesTotal)}</dd>
                <dt>Media</dt><dd>{formatSpeed(current.speed)}</dd>
                <dt>Quedan</dt><dd>{current.state === 'copy' ? formatEta(current.etaSeconds) : '—'}</dd>
                <dt>Ficheros</dt><dd>{current.filesDone} de {current.filesTotal}</dd>
                <dt>Ya estaban</dt><dd>{current.filesSkipped}</dd>
                <dt title="Ficheros ya entregados que se volvieron a copiar porque se borraron en el dispositivo. No cuentan.">Recopiados</dt><dd>{current.filesRecopied}</dd>
                <dt>Fallaron</dt><dd className={current.filesFailed ? 'bad' : ''}>{current.filesFailed}</dd>
                <dt>Prioridad</dt><dd>{current.priority}</dd>
              </dl>
              {current.now.length > 0 && (
                <div className="nowlist">{current.now.map(n => <div key={n.name}><span>{n.name}</span><b>{n.percent}%</b></div>)}</div>
              )}
              <Actions ids={[current.id]} paused={current.isPaused} act={act} />
            </>
          ) : chosen.length > 1 ? (
            <>
              <h2><Icon name="check" size={18} /><span>{chosen.length} destinos seleccionados</span></h2>
              <dl>
                <dt>Copiado</dt><dd>{formatBytes(chosen.reduce((s, t) => s + t.bytesDone, 0))} de {formatBytes(chosen.reduce((s, t) => s + t.bytesTotal, 0))}</dd>
                <dt>Ficheros</dt><dd>{chosen.reduce((s, t) => s + t.filesDone, 0)} de {chosen.reduce((s, t) => s + t.filesTotal, 0)}</dd>
              </dl>
              <Actions ids={chosen.map(t => t.id)} paused={chosen.every(t => t.isPaused)} act={act} />
              <div className="sub" style={{ marginTop: 0 }}>Lo que arrastres a la ventana se copiará solo a estos {chosen.length}. Esc para quitar la selección.</div>
            </>
          ) : (
            <div className="sub" style={{ marginTop: 0 }}>Selecciona un destino para ver su detalle. Cmd+clic o Mayús+clic para elegir varios.</div>
          )}
          <div className="hint"><Icon name="drag" size={20} /><span>{selection.length > 0
            ? <>Lo que arrastres va <b>solo a {selection.length === 1 ? 'el seleccionado' : `los ${selection.length} seleccionados`}</b>.</>
            : <>Arrastra sobre una fila para <b>solo ese</b>, o fuera de las filas para <b>todos</b>. Selecciona varios con Cmd+clic.</>}</span></div>
        </aside>
      </div>

      <footer className="log">
        <button className="log-head" onClick={toggleLog} aria-expanded={logOpen}>
          <span className={`chev${logOpen ? ' open' : ''}`}>›</span>Lo que va pasando
          {!online && <span className="bad">· sin conexión con el engine</span>}
          {!logOpen && newBad > 0 && <span className="pill">{newBad} {newBad === 1 ? 'error' : 'errores'}</span>}
        </button>
        {logOpen && (
          <div className="log-body">
            {feed.length === 0 && <span className="mute">Nada todavía.</span>}
            {feed.map(f => <FeedRow key={f.seq} item={f} />)}
          </div>
        )}
      </footer>

      {drag && (
        <div className={`overlay${dropAll ? ' all' : ''}`}>
          <div><Icon name="drag" size={16} />{dropLabel}</div>
        </div>
      )}
      {error && <div className="banner" role="alert">{error}</div>}
    </div>
  );
}

function RamMeter({ snapshot }: { snapshot?: Snapshot }) {
  const total = snapshot?.systemRamTotal ?? 0;
  const free = snapshot?.systemRamAvailable;
  const used = free != null && total > 0 ? Math.min(100, (1 - free / total) * 100) : 0;
  const tone = free == null ? 'var(--mute)' : used > 90 ? 'var(--bad)' : used > 75 ? 'var(--warn)' : 'var(--ok)';
  const title = `RAM del equipo: ${free != null ? `${formatRam(free)} disponibles de ` : ''}${formatRam(total)}`
    + `\nBúfer de copia: ${formatBytes(snapshot?.sharedRamInUse ?? 0)} en uso de ${formatBytes(snapshot?.sharedRamCapacity ?? 0)}`;
  return (
    <span className="ram" title={title}>
      <span className="stat">RAM <b>{free != null ? formatRam(free) : '—'}</b> libres de <b>{formatRam(total)}</b></span>
      <span className="meter" aria-hidden="true"><i style={{ width: `${used}%`, background: tone }} /></span>
      <span className="stat buf">· búfer <b>{formatBytes(snapshot?.sharedRamInUse ?? 0)}</b> de {formatBytes(snapshot?.sharedRamCapacity ?? 0)}</span>
    </span>
  );
}

function Actions({ ids, paused, act }: { ids: number[]; paused: boolean; act: (ids: number[], a: Action) => void }) {
  return (
    <div className="acts">
      {paused
        ? <button className="btn" onClick={() => act(ids, 'resume')}><Icon name="play" size={13} />Continuar</button>
        : <button className="btn" onClick={() => act(ids, 'pause')}><Icon name="pause" size={13} />Pausar</button>}
      <button className="btn" onClick={() => act(ids, 'priority')}><Icon name="up" size={13} />Prioridad</button>
      <button className="btn danger" onClick={() => act(ids, 'cancel')}><Icon name="x" size={13} />Cancelar</button>
    </div>
  );
}

function FeedRow({ item }: { item: FeedItem }) {
  const time = new Date(item.at).toLocaleTimeString('es-ES', { hour12: false });
  return <><time>{time}</time><span className={item.level}>{item.text}</span></>;
}
