import { useEffect, useMemo, useRef, useState } from 'react';
import { api, formatBytes, type TargetView, type WorkItem, type WorkState } from '../api';
import { Confirm } from '../Confirm';
import { FileRing } from '../FileRing';
import { Icon } from '../icons';
import { deviceName } from '../model';
import { FilterMenu } from '../FilterMenu';
import { Marquee } from '../Marquee';
import { useMarquee } from '../useMarquee';

const filters: { key: WorkState | 'all'; label: string; icon: 'files' | 'clock' | 'copying' | 'check' | 'alert' }[] = [
  { key: 'all', label: 'Todo', icon: 'files' },
  { key: 'queued', label: 'Por copiar', icon: 'clock' },
  { key: 'copying', label: 'Copiando', icon: 'copying' },
  { key: 'done', label: 'Copiado', icon: 'check' },
  { key: 'failed', label: 'Con error', icon: 'alert' },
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

/** Cuántas filas se pintan como mucho (una sesión larga entrega miles). */
const maxRows = 3000;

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
    default: return <span className="estate mute"><Icon name="x" size={13} />Cancelado</span>;
  }
}

/**
 * La lista de trabajo del destino, en el explorador: lo que copia, lo que espera (en el orden en que se
 * copiará), lo fallido, lo cancelado y lo entregado. Se cancela un fichero o se pide copiarlo primero.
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

  // Cada segundo mientras se mira (el orden y el % cambian); para lo que ya acabó basta.
  useEffect(() => {
    let alive = true;
    api.work(target.id).then(w => { if (alive) setItems(prev => keepOrder(prev, w)); }).catch(() => { /* la siguiente vez */ });
    const id = setTimeout(() => setTick(t => t + 1), 1000);
    return () => { alive = false; clearTimeout(id); };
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
  const chosen = shown.filter(x => selection.includes(x.key)).map(x => x.w);
  const canFirst = chosen.filter(w => w.state === 'queued' && w.id > 0);
  const canCancel = chosen.filter(w => (w.state === 'queued' || w.state === 'copying') && w.id > 0);
  // Eliminar: lo que falta, lo fallido y lo cancelado sale de la lista (lo que espera no se copia);
  // lo ya copiado se borra del dispositivo, si deja borrar.
  const toRemove = chosen.filter(w => w.state !== 'done' && w.id > 0);
  const toDelete = canDelete ? chosen.filter(w => w.state === 'done') : [];
  const toEliminate = toRemove.length + toDelete.length;
  const pendingBytes = (items ?? []).map(x => x.w).filter(w => w.state === 'queued' || w.state === 'copying').reduce((n, w) => n + w.length - w.written, 0);

  // Como en el explorador: clic, ⌘/Ctrl+clic para sumar o quitar, Mayús+clic para un tramo.
  const select = (key: string, ev: React.MouseEvent) => {
    if (ev.metaKey || ev.ctrlKey) {
      setSelection(s => (s.includes(key) ? s.filter(k => k !== key) : [...s, key]));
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
      document.querySelector(`[data-key="${CSS.escape(next)}"]`)?.scrollIntoView({ block: 'nearest' });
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
      <button className="ib" data-tip="Copiar primero lo seleccionado" aria-label="Copiar primero" disabled={!canFirst.length} onClick={first}><Icon name="up" size={15} /></button>
      <button className="ib danger" data-tip="Cancelar lo seleccionado que falta por copiar" aria-label="Cancelar" disabled={!canCancel.length} onClick={() => setAskCancel(true)}><Icon name="x" size={15} /></button>
      <button className="ib danger" aria-label="Eliminar" disabled={!toEliminate} onClick={() => setAskDelete(true)}
        data-tip={`Eliminar lo seleccionado:\nlo que falta por copiar, con error o cancelado sale de la lista${canDelete ? '\ny lo ya copiado se borra del dispositivo' : '\n(lo ya copiado no: este dispositivo no deja borrar)'}`}>
        <Icon name="trash" size={15} /></button>
    </header>

    <main ref={listRef} className="list" onMouseDown={marquee.onMouseDown} onClick={e => e.target === e.currentTarget && setSelection([])}>
      <Marquee box={marquee.box} />
      {items && (
        <table className="etable wtable" aria-label={`Lista de trabajo de ${deviceName(target)}`} aria-multiselectable="true">
          <colgroup><col /><col className="c-state" /><col className="c-size" /></colgroup>
          <thead><tr><th>Fichero</th><th>Estado</th><th className="r">Tamaño</th></tr></thead>
          <tbody>
            {shown.slice(0, maxRows).map(({ w, key }) => (
              <tr key={key} data-key={key} aria-selected={selection.includes(key)} className={selection.includes(key) ? 'sel' : ''}
                onClick={ev => select(key, ev)}
                onContextMenu={ev => {
                  ev.preventDefault();
                  ev.stopPropagation();
                  if (!selection.includes(key)) setSelection([key]);
                  setMenu({ x: Math.min(ev.clientX, window.innerWidth - 220), y: Math.min(ev.clientY, window.innerHeight - 120) });
                }}>
                <td><div className="ename"><Icon name="file" size={16} /><span className={w.state === 'queued' ? 'mute' : ''} data-tip={w.path}>{w.path}</span></div></td>
                <td><StateCell w={w} /></td>
                <td className="r">{formatBytes(w.length)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {items && shown.length === 0 && (
        <div className="blank"><Icon name="list" size={22} /><b>Nada aquí</b><span>{filter === 'all' ? 'A este dispositivo no se le ha tirado nada en esta sesión.' : 'Ningún fichero en este estado.'}</span></div>
      )}
    </main>

    <div className="efoot">
      <span>{shown.length.toLocaleString('es')} fichero{shown.length === 1 ? '' : 's'}{shown.length > maxRows ? ` (se muestran ${maxRows.toLocaleString('es')})` : ''}</span>
      {pendingBytes > 0 && <span>Queda {formatBytes(pendingBytes)}</span>}
      {chosen.length > 0 && <span>{chosen.length} seleccionado{chosen.length === 1 ? '' : 's'}</span>}
    </div>

    {menu && (
      <div className="menu" style={{ left: menu.x, top: menu.y }} role="menu" onClick={e => e.stopPropagation()}>
        <button role="menuitem" disabled={!canFirst.length} onClick={first}><Icon name="up" size={13} />Copiar primero{canFirst.length > 1 ? ` (${canFirst.length})` : ''}</button>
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
