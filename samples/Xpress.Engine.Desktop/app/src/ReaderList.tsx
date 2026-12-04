import { useEffect, useState } from 'react';
import { api, formatBytes, formatSpeed, maxReaderWorkers, type ReaderState, type ReaderView, type TargetView } from './api';
import { NowFile } from './FileRing';
import { Icon } from './icons';
import { deviceName } from './model';

const waiting: Partial<Record<ReaderState, string>> = {
  waitingFreeRam: 'esperando RAM libre',
  waitingWriters: 'esperando a que escriban',
  waitingPaused: 'destinos en pausa',
  finished: 'leído, terminan de escribir',
};

/** Cada lector como un escritor más: su total, el círculo del fichero que lee, velocidad y por qué espera. */
export function ReaderList({ readers: all, targets, selected, onSelect, fail }: {
  readers: ReaderView[]; targets: TargetView[]; fail: (e: unknown) => void;
  /** Lector seleccionado (siempre uno si hay lectores): los botones de lector de abajo actúan sobre él. */
  selected: string | null;
  onSelect: (id: string) => void;
}) {
  // Clic derecho: trabajadores y ayudantes del lector.
  const [menu, setMenu] = useState<{ id: string; x: number; y: number } | null>(null);
  useEffect(() => {
    if (!menu) return;
    const close = () => setMenu(null);
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') close(); };
    window.addEventListener('mousedown', close);
    window.addEventListener('keydown', esc);
    return () => { window.removeEventListener('mousedown', close); window.removeEventListener('keydown', esc); };
  }, [menu]);

  // Solo los compartidos: el lector aislado es parte de su destino y no se muestra aparte.
  const readers = all.filter(r => !r.isIsolated);
  if (readers.length === 0) return null;
  const open = readers.find(r => r.id === menu?.id);
  const workers = (r: ReaderView, value: number) => { setMenu(null); api.setReaderWorkers(r.root, value).catch(fail); };
  const nameOf = (id: number) => { const t = targets.find(x => x.id === id); return t ? deviceName(t) : `#${id}`; };
  return (
    <div className="rlist" role="listbox" aria-label="Lectores">
      {readers.length > 0 && <div className="lhead"><Icon name="reading" size={12} />Lectores<span>{readers.length}</span></div>}
      {readers.map(r => {
        const wait = waiting[r.state];
        const color = wait ? 'var(--warn)' : 'var(--ok)';
        const filePct = r.fileLength > 0 ? (100 * r.fileRead) / r.fileLength : 0;
        const pct = r.bytesTotal > 0 ? (100 * r.bytesRead) / r.bytesTotal : 0;
        const ids = r.targetIds;
        const to = ids.length === 1 ? `→ ${nameOf(ids[0])}` : ids.length > 1 ? `→ ${ids.length} destinos` : '';
        return (
          <div className={`drow reader-row${selected === r.id ? ' sel' : ''}`} key={r.id} role="option" aria-selected={selected === r.id}
            onMouseDown={e => e.stopPropagation()} onClick={() => onSelect(r.id)}
            onContextMenu={e => {
              e.preventDefault();
              onSelect(r.id);
              setMenu({ id: r.id, x: Math.min(e.clientX, window.innerWidth - 220), y: Math.min(e.clientY, window.innerHeight - 200) });
            }}>
            <span className="dicon" style={{ color }}><Icon name="reading" size={18} /></span>
            <div className="dmain">
              <div className="l1">
                <span className="name" data-tip={r.root}>{r.name}</span>
                <span className="prio" data-tip={`${r.parallel} trabajador${r.parallel === 1 ? '' : 'es'}: lee hasta ${r.parallel} fichero${r.parallel === 1 ? '' : 's'} a la vez\n(solo los usa si hay destinos esperando)${r.reading > 1 ? `\nAhora lee ${r.reading}` : ''}\nClic derecho para cambiarlos`}>
                  ×{r.parallel}
                </span>
                {r.helpers.map(h => (
                  <span key={h.folder} className="helper" data-tip={`${h.name} ayuda a ${r.name}\nLeyó ${h.filesRead} fichero${h.filesRead === 1 ? '' : 's'} (${formatBytes(h.bytesRead)})${h.reading ? ` · ahora ${h.reading}` : ''}\n${h.folder}`}>
                    <Icon name="help" size={11} />{h.name}{h.speed > 0 && <small>{formatSpeed(h.speed)}</small>}
                  </span>
                ))}
                {to && <span className="mute">{to}</span>}
              </div>
              <div className="l2">
                <span>{formatBytes(r.bytesRead)}/{formatBytes(r.bytesTotal)}</span>
                <span>{r.filesRead}/{r.filesTotal}</span>
              </div>
            </div>
            <div className="dside">
              <div className="nums">
                <span data-tip="Velocidad de lectura">{formatSpeed(r.speed)}</span>
                <span className={wait ? 'warn' : ''}>{wait ?? 'leyendo'}</span>
                <b>{Math.floor(pct)}%</b>
              </div>
              {/* Como un escritor: el círculo es el fichero que lee (nombre y %, en el tooltip); la barra, el total. */}
              <div className="tline">
                <NowFile current={r.file ? { name: r.file, percent: filePct } : null} color={color} />
                <div className="track"><i style={{ width: `${pct}%`, background: color }} /></div>
              </div>
            </div>
          </div>
        );
      })}
      {open && menu && (
        <div className="menu" style={{ left: menu.x, top: menu.y }} role="menu" onMouseDown={e => e.stopPropagation()}>
          <div className="menu-title">Trabajadores de {open.name}</div>
          <div className="seg" role="radiogroup" aria-label={`Trabajadores de ${open.name}`}>
            {Array.from({ length: maxReaderWorkers }, (_, i) => i + 1).map(n => (
              <button key={n} role="radio" aria-checked={open.parallel === n} className={open.parallel === n ? 'on' : ''}
                data-tip={`Leer hasta ${n} fichero${n === 1 ? '' : 's'} a la vez`} onClick={() => workers(open, n)}>{n}</button>
            ))}
          </div>
          {open.helpers.length > 0 && <hr />}
          {open.helpers.map(h => (
            <button key={h.folder} role="menuitem" onClick={() => { setMenu(null); api.unhelpReader(open.root, h.folder).catch(fail); }}>
              <Icon name="x" size={13} />Quitar ayudante {h.name}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
