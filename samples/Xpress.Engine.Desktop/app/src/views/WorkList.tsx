import { useEffect, useMemo, useRef, useState } from 'react';
import { api, formatBytes, type TargetView, type WorkItem, type WorkState } from '../api';
import { Confirm } from '../Confirm';
import { FileRing } from '../FileRing';
import { Icon } from '../icons';
import { deviceName } from '../model';
import { FilterMenu } from '../FilterMenu';
import { Marquee } from '../Marquee';
import { useMarquee } from '../useMarquee';

const filters: { key: WorkState | 'all'; label: string; icon: 'files' | 'clock' | 'copying' | 'check' | 'alert' | 'hdd' }[] = [
  { key: 'all', label: 'Todo', icon: 'files' },
  { key: 'queued', label: 'Por copiar', icon: 'clock' },
  { key: 'copying', label: 'Copiando', icon: 'copying' },
  { key: 'done', label: 'Copiado', icon: 'check' },
  { key: 'failed', label: 'Con error', icon: 'alert' },
  { key: 'noroom', label: 'No caben', icon: 'hdd' },
];

/** Una fila de la lista con su clave fija. */
interface Row { w: WorkItem; key: string }

/**
 * La lista se relee cada segundo mientras se copia. Para que no se mueva bajo el ratón ni cambie lo
 * seleccionado, cada fichero tiene una clave fija (su ruta, que no cambia al pasar de «por copiar» a
 * «copiado») y conserva su sitio: lo nuevo va al final.
 */
function keepOrder(prev: Row[] | undefined, next: WorkItem[]): Row[] {
  const seen = new Set<string>();
  const rows = next.map(w => {
    // La misma ruta dos veces (copiado y otra vez en cola): la segunda, aparte. La clave nunca se
    // repite: si hay dos filas iguales, se seleccionarían las dos a la vez.
    let key = seen.has(w.path) ? `${w.path}|${w.state}` : w.path;
    for (let n = 2; seen.has(key); n++) key = `${w.path}|${w.state}|${n}`;
    seen.add(w.path);
    seen.add(key);
    return { w, key };
  });
  if (!prev) return rows;
  const at = new Map(prev.map((r, i) => [r.key, i]));
  return rows
    .map((r, i) => ({ r, pos: at.get(r.key) ?? prev.length + i }))
    .sort((a, b) => a.pos - b.pos)
    .map(x => x.r);
}

/**
 * Lista virtualizada, como el ListView del Copier: solo se pintan las filas que se ven (más un margen),
 * aunque la lista tenga decenas de miles. La altura de fila se mide en la primera que se pinta.
 */
const defaultRowHeight = 33;
const overscan = 12;

function StateCell({ w }: { w: WorkItem }) {
  switch (w.state) {
    case 'copying': {
      const pct = w.length > 0 ? (100 * w.written) / w.length : 0;
      return <span className="estate acc"><FileRing percent={pct} label={`Copiando ${w.path}`} /><b>{Math.floor(pct)}%</b></span>;
    }
    case 'queued': return w.first
      ? <span className="estate acc" data-tip="Se copia antes que lo demás"><Icon name="up" size={13} />Primero</span>
      : <span className="estate mute">Por copiar</span>;
    case 'done': return <span className="estate ok"><Icon name="check" size={13} />Copiado</span>;
    case 'failed': return <span className="estate bad" data-tip={w.reason ?? undefined}><Icon name="alert" size={13} />Error</span>;
    case 'noroom': return <span className="estate warn" data-tip={w.reason ?? 'No cabe en el espacio libre del dispositivo'}><Icon name="hdd" size={13} />No cabe</span>;
    default: return <span className="estate mute"><Icon name="x" size={13} />Cancelado</span>;
  }
}

/**
 * La lista de trabajo del destino, en el explorador: lo que copia, lo que espera (en el orden en que se
 * copiará), lo fallido, lo que no cabe, lo cancelado y lo entregado. Se cancela un fichero o se pide
 * copiarlo primero; lo que no cabe se encola otra vez, se quita o se vacía.
 */
export function WorkList({ target, canDelete, onBack, fail }: {
  target: TargetView;
  /** El dispositivo deja borrar (se elige en Dispositivos). */
  canDelete: boolean;
  onBack: () => void;
  fail: (e: unknown) => void;
}) {
  const [items, setItems] = useState<Row[]>();
  const [filter, setFilter] = useState<WorkState | 'all'>('all');
  const [selection, setSelection] = useState<string[]>([]);
  const [anchor, setAnchor] = useState<string>();
  // Seleccionar arrastrando un rectángulo, como en el explorador y el Finder.
  const listRef = useRef<HTMLElement>(null);
  const selectionRef = useRef<string[]>([]);
  useEffect(() => { selectionRef.current = selection; });
  const marquee = useMarquee<string>({
    container: listRef,
    selector: '[data-key]',
    keyOf: el => el.getAttribute('data-key'),
    current: () => selectionRef.current,
    onSelect: keys => setSelection(prev => (prev.length === keys.length && prev.every((x, i) => x === keys[i]) ? prev : keys)),
  });
  const [menu, setMenu] = useState<{ x: number; y: number } | null>(null);
  const [askCancel, setAskCancel] = useState(false);
  const [askDelete, setAskDelete] = useState(false);
  const [tick, setTick] = useState(0);
  const selected = useMemo(() => new Set(selection), [selection]);
  // Lo que se ve de la lista: desde dónde y cuánto alto (para pintar solo esas filas).
  const [view, setView] = useState({ top: 0, height: 800 });
  const [rowHeight, setRowHeight] = useState(defaultRowHeight);
  const firstRow = useRef<HTMLTableRowElement | null>(null);
  useEffect(() => {
    const list = listRef.current;
    if (!list) return;
    const update = () => setView(v => (v.top === list.scrollTop && v.height === list.clientHeight ? v : { top: list.scrollTop, height: list.clientHeight }));
    update();
    const observer = new ResizeObserver(update);
    observer.observe(list);
    list.addEventListener('scroll', update, { passive: true });
    return () => { observer.disconnect(); list.removeEventListener('scroll', update); };
  }, []);
  useEffect(() => {
    const h = firstRow.current?.getBoundingClientRect().height;
    if (h && Math.abs(h - rowHeight) > 0.5) setRowHeight(h);
  });

  // Cada segundo mientras se mira (el orden y el % cambian). La siguiente petición sale cuando llega
  // la respuesta, nunca dos a la vez (como el temporizador del Copier, que no se solapa).
  useEffect(() => {
    let alive = true;
    let timer: number | undefined;
    api.work(target.id)
      .then(w => { if (alive) setItems(prev => keepOrder(prev, w)); })
      .catch(() => { /* la siguiente vez */ })
      .finally(() => { if (alive) timer = window.setTimeout(() => setTick(t => t + 1), 1000); });
    return () => { alive = false; clearTimeout(timer); };
  }, [target.id, tick]);
  useEffect(() => {
    const close = () => setMenu(null);
    window.addEventListener('click', close);
    return () => window.removeEventListener('click', close);
  }, []);

  const counts = useMemo(() => {
    const c: Record<string, number> = { all: items?.length ?? 0 };
    for (const x of items ?? []) c[x.w.state] = (c[x.w.state] ?? 0) + 1;
    return c;
  }, [items]);
  const shown = useMemo(() => (items ?? []).filter(x => filter === 'all' || x.w.state === filter), [items, filter]);
  const chosen = useMemo(() => shown.filter(x => selected.has(x.key)).map(x => x.w), [shown, selected]);
  const canFirst = chosen.filter(w => w.state === 'queued' && w.id > 0);
  const canCancel = chosen.filter(w => (w.state === 'queued' || w.state === 'copying') && w.id > 0);
  // «No caben»: lo elegido de ahí, o toda la lista si no se elige nada de ella.
  const canRequeue = chosen.filter(w => w.state === 'noroom');
  const noRoom = counts.noroom ?? 0;
  const [askClear, setAskClear] = useState(false);
  // Eliminar: lo que falta, lo fallido y lo cancelado sale de la lista (lo que espera no se copia);
  // lo ya copiado se borra del dispositivo, si deja borrar.
  const toRemove = chosen.filter(w => w.state !== 'done' && w.id > 0);
  const toDelete = canDelete ? chosen.filter(w => w.state === 'done') : [];
  const toEliminate = toRemove.length + toDelete.length;
  const pendingBytes = useMemo(() => (items ?? []).reduce((n, { w }) => (w.state === 'queued' || w.state === 'copying' ? n + w.length - w.written : n), 0), [items]);
  // Las filas que se ven, con un margen arriba y abajo.
  const start = Math.max(0, Math.floor(view.top / rowHeight) - overscan);
  const end = Math.min(shown.length, Math.ceil((view.top + view.height) / rowHeight) + overscan);

  // Como en el explorador: clic, ⌘/Ctrl+clic para sumar o quitar, Mayús+clic para un tramo.
  const select = (key: string, ev: React.MouseEvent) => {
    if (ev.metaKey || ev.ctrlKey) {
      setSelection(s => (selected.has(key) ? s.filter(k => k !== key) : [...s, key]));
      setAnchor(key);
    } else if (ev.shiftKey && anchor) {
      const keys = shown.map(x => x.key);
      const [a, b] = [keys.indexOf(anchor), keys.indexOf(key)].sort((x, y) => x - y);
      setSelection(a < 0 ? [key] : keys.slice(a, b + 1));
    } else {
      setSelection([key]);
      setAnchor(key);
    }
  };

  // Teclado, como en el explorador: flechas (con Mayús, amplían), ⌘/Ctrl+A, Escape y Suprimir.
  const onKey = (ev: KeyboardEvent) => {
    if (['INPUT', 'TEXTAREA', 'SELECT'].includes((ev.target as HTMLElement).tagName)) return;
    if (askCancel || askDelete || document.querySelector('.modal')) return;
    const keys = shown.map(x => x.key);
    const mod = ev.metaKey || ev.ctrlKey;
    if (mod && ev.key.toLowerCase() === 'a') { ev.preventDefault(); setSelection(keys); }
    // Escape: quita la selección; si no hay nada seleccionado, sale del explorador.
    else if (ev.key === 'Escape') { if (menu) setMenu(null); else if (selection.length) setSelection([]); else onBack(); }
    else if ((ev.key === 'Delete' || (ev.metaKey && ev.key === 'Backspace')) && toEliminate) { ev.preventDefault(); setAskDelete(true); }
    else if (ev.key === 'ArrowDown' || ev.key === 'ArrowUp') {
      ev.preventDefault();
      const at = keys.indexOf(selection[selection.length - 1] ?? '');
      const next = keys[Math.max(0, Math.min(keys.length - 1, at + (ev.key === 'ArrowDown' ? 1 : -1)))];
      if (!next) return;
      // Tras seleccionar arrastrando no hay ancla: vale el primero de lo seleccionado.
      const from = anchor && selection.includes(anchor) ? anchor : selection[0];
      if (ev.shiftKey && from) {
        const [a, b] = [keys.indexOf(from), keys.indexOf(next)].sort((x, y) => x - y);
        // El tramo desde el ancla; el último es el de la flecha, para seguir desde él.
        setSelection([...keys.slice(a, b + 1).filter(k => k !== next), next]);
      } else { setSelection([next]); setAnchor(next); }
      // La fila puede no estar pintada (lista virtualizada): se lleva el scroll a su sitio.
      const list = listRef.current;
      const at2 = keys.indexOf(next);
      if (list && at2 >= 0) {
        const top = at2 * rowHeight;
        const head = list.querySelector('thead')?.getBoundingClientRect().height ?? 0;
        if (top < list.scrollTop) list.scrollTop = top;
        else if (top + rowHeight + head > list.scrollTop + list.clientHeight) list.scrollTop = top + rowHeight + head - list.clientHeight;
      }
    }
  };
  const keyRef = useRef(onKey);
  useEffect(() => { keyRef.current = onKey; });
  useEffect(() => {
    const listen = (ev: KeyboardEvent) => keyRef.current(ev);
    window.addEventListener('keydown', listen);
    return () => window.removeEventListener('keydown', listen);
  }, []);
  const first = () => {
    setMenu(null);
    api.firstWork(target.id, canFirst.map(w => w.id)).then(() => setTick(t => t + 1)).catch(fail);
  };
  const remove = () => {
    setAskDelete(false);
    const removing = toRemove.map(w => w.id);
    const deleting = toDelete.map(w => w.path);
    setSelection([]);
    if (removing.length) api.removeWork(target.id, removing).then(() => setTick(t => t + 1)).catch(fail);
    if (deleting.length) api.deleteEntries(target.id, deleting)
      .then(r => {
        setTick(t => t + 1);
        if (!r.running && r.failed.length) fail(new Error(r.failed.length === 1 ? `${r.failed[0].path}: ${r.failed[0].reason}` : `${r.failed.length} sin borrar: ${r.failed[0].reason}`));
      })
      .catch(fail);
  };
  const requeue = () => {
    setMenu(null);
    api.requeueNoRoom(target.id, canRequeue.length ? canRequeue.map(w => w.id) : undefined)
      .then(() => { setSelection([]); setTick(t => t + 1); }).catch(fail);
  };
  const clear = () => {
    setAskClear(false);
    api.clearNoRoom(target.id).then(() => { setSelection([]); setTick(t => t + 1); }).catch(fail);
  };
  const cancel = () => {
    setAskCancel(false);
    api.cancelWork(target.id, canCancel.map(w => w.id)).then(() => { setSelection([]); setTick(t => t + 1); }).catch(fail);
  };

  return <>
    <header className="counters ehead">
      <button className="ib" data-tip="Volver a los destinos" aria-label="Volver" onClick={onBack}><Icon name="back" size={15} /></button>
      <FilterMenu label="Mostrar" value={filter} onChange={f => { setFilter(f); setSelection([]); }}
        options={filters.map(f => ({ ...f, count: counts[f.key] ?? 0, tone: f.key === 'failed' && counts.failed ? 'bad' as const : f.key === 'done' ? 'ok' as const : undefined }))} />
      <span className="grow" />
      {noRoom > 0 && <>
        <button className="ib" aria-label="Encolar otra vez" disabled={!canRequeue.length && !noRoom} onClick={requeue}
          data-tip={canRequeue.length ? `Encolar otra vez lo seleccionado de «No caben» (${canRequeue.length})` : `Encolar otra vez «No caben» (${noRoom}): entra en orden lo que ya cabe`}>
          <Icon name="retry" size={15} /></button>
        <button className="ib danger" aria-label="Vaciar «No caben»" data-tip="Vaciar «No caben»: no se copiarán" onClick={() => setAskClear(true)}>
          <Icon name="hdd" size={15} /></button>
      </>}
      <button className="ib" data-tip="Copiar primero lo seleccionado" aria-label="Copiar primero" disabled={!canFirst.length} onClick={first}><Icon name="up" size={15} /></button>
      <button className="ib danger" data-tip="Cancelar lo seleccionado que falta por copiar" aria-label="Cancelar" disabled={!canCancel.length} onClick={() => setAskCancel(true)}><Icon name="x" size={15} /></button>
      <button className="ib danger" aria-label="Eliminar" disabled={!toEliminate} onClick={() => setAskDelete(true)}
        data-tip={`Eliminar lo seleccionado:\nlo que falta por copiar, con error, que no cabe o cancelado sale de la lista${canDelete ? '\ny lo ya copiado se borra del dispositivo' : '\n(lo ya copiado no: este dispositivo no deja borrar)'}`}>
        <Icon name="trash" size={15} /></button>
    </header>

    <main ref={listRef} className="list" onMouseDown={marquee.onMouseDown} onClick={e => e.target === e.currentTarget && setSelection([])}>
      <Marquee box={marquee.box} />
      {items && (
        <table className="etable wtable" aria-label={`Lista de trabajo de ${deviceName(target)}`} aria-multiselectable="true">
          <colgroup><col /><col className="c-state" /><col className="c-size" /></colgroup>
          <thead><tr><th>Fichero</th><th>Estado</th><th className="r">Tamaño</th></tr></thead>
          <tbody>
            {start > 0 && <tr aria-hidden="true"><td colSpan={3} className="vspace" style={{ height: start * rowHeight }} /></tr>}
            {shown.slice(start, end).map(({ w, key }, i) => (
              <tr key={key} ref={i === 0 ? firstRow : undefined} data-key={key} aria-selected={selected.has(key)} className={selected.has(key) ? 'sel' : ''}
                onClick={ev => select(key, ev)}
                onContextMenu={ev => {
                  ev.preventDefault();
                  ev.stopPropagation();
                  if (!selected.has(key)) setSelection([key]);
                  setMenu({ x: Math.min(ev.clientX, window.innerWidth - 220), y: Math.min(ev.clientY, window.innerHeight - 120) });
                }}>
                <td><div className="ename"><Icon name="file" size={16} /><span className={w.state === 'queued' ? 'mute' : ''} data-tip={w.path}>{w.path}</span></div></td>
                <td><StateCell w={w} /></td>
                <td className="r">{formatBytes(w.length)}</td>
              </tr>
            ))}
            {end < shown.length && <tr aria-hidden="true"><td colSpan={3} className="vspace" style={{ height: (shown.length - end) * rowHeight }} /></tr>}
          </tbody>
        </table>
      )}
      {items && shown.length === 0 && (
        <div className="blank"><Icon name="list" size={22} /><b>Nada aquí</b><span>{filter === 'all' ? 'A este dispositivo no se le ha tirado nada en esta sesión.' : 'Ningún fichero en este estado.'}</span></div>
      )}
    </main>

    <div className="efoot">
      <span>{shown.length.toLocaleString('es')} fichero{shown.length === 1 ? '' : 's'}</span>
      {pendingBytes > 0 && <span>Queda {formatBytes(pendingBytes)}</span>}
      {chosen.length > 0 && <span>{chosen.length} seleccionado{chosen.length === 1 ? '' : 's'}</span>}
    </div>

    {menu && (
      <div className="menu" style={{ left: menu.x, top: menu.y }} role="menu" onClick={e => e.stopPropagation()}>
        <button role="menuitem" disabled={!canFirst.length} onClick={first}><Icon name="up" size={13} />Copiar primero{canFirst.length > 1 ? ` (${canFirst.length})` : ''}</button>
        {canRequeue.length > 0 && <button role="menuitem" onClick={requeue}><Icon name="retry" size={13} />Encolar otra vez{canRequeue.length > 1 ? ` (${canRequeue.length})` : ''}</button>}
        <hr />
        <button role="menuitem" className="danger" disabled={!canCancel.length} onClick={() => { setMenu(null); setAskCancel(true); }}>
          <Icon name="x" size={13} />Cancelar{canCancel.length > 1 ? ` (${canCancel.length})` : ''}</button>
        <button role="menuitem" className="danger" disabled={!toEliminate} onClick={() => { setMenu(null); setAskDelete(true); }}>
          <Icon name="trash" size={13} />Eliminar{toEliminate > 1 ? ` (${toEliminate})` : ''}</button>
      </div>
    )}
    {askCancel && (
      <Confirm text={`Se cancela${canCancel.length === 1 ? '' : 'n'} ${canCancel.length} fichero${canCancel.length === 1 ? '' : 's'} de ${deviceName(target)}`}
        detail="No se copiarán a este dispositivo. Lo ya copiado se queda."
        yes="Cancelar" onYes={cancel} onNo={() => setAskCancel(false)} />
    )}
    {askClear && (
      <Confirm text={`Se vacía «No caben» de ${deviceName(target)}`}
        detail={`${noRoom} fichero${noRoom === 1 ? '' : 's'} sale${noRoom === 1 ? '' : 'n'} de la lista y no se copia${noRoom === 1 ? '' : 'n'}.`}
        yes="Vaciar" onYes={clear} onNo={() => setAskClear(false)} />
    )}
    {askDelete && (
      <Confirm text={`Se elimina${toEliminate === 1 ? '' : 'n'} ${toEliminate} fichero${toEliminate === 1 ? '' : 's'} de ${deviceName(target)}`}
        detail={[
          toRemove.length ? `${toRemove.length} sale${toRemove.length === 1 ? '' : 'n'} de la lista: lo que falta no se copia.` : '',
          toDelete.length ? `${toDelete.length} ya copiado${toDelete.length === 1 ? ' se borra' : 's se borran'} del dispositivo y no se puede${toDelete.length === 1 ? '' : 'n'} recuperar desde aquí.` : '',
        ].filter(Boolean).join(' ')}
        yes="Eliminar" onYes={remove} onNo={() => setAskDelete(false)} />
    )}
  </>;
}
