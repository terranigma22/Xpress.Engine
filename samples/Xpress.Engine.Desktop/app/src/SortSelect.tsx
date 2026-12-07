import { useEffect, useRef, useState } from 'react';
import { Icon } from './icons';
import { sortKeys, type DeviceSort } from './model';
import { isMac } from './platform';

const altKey = isMac ? '⌥' : 'Alt';

/**
 * Orden de los destinos, al lado del filtro. Cerrado enseña el icono del orden elegido; el tooltip
 * dice cuál es. «Manual»: se arrastran los destinos para colocarlos.
 */
export function SortSelect({ value, onChange }: { value: DeviceSort; onChange: (s: DeviceSort) => void }) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) setOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); setOpen(false); } };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [open]);

  const current = sortKeys.find(k => k.key === value.key) ?? sortKeys[0];
  const tip = current.key === 'manual'
    ? `Orden: manual\n(arrastra con ${altKey} pulsada para colocar)`
    : `Orden: ${current.label.toLowerCase()}, ${value.desc ? 'descendente' : 'ascendente'}`;

  return (
    <div className="fsel" ref={root}>
      <button className={`chip${value.key !== 'arrival' || value.desc ? ' on' : ''}`} aria-haspopup="listbox" aria-expanded={open}
        aria-label="Ordenar destinos" data-tip={open ? undefined : tip} onClick={() => setOpen(o => !o)}>
        <Icon name={current.key === 'manual' ? 'grip' : 'sort'} size={13} />
        <span>{current.label}</span>
        {current.directed && <Icon name={value.desc ? 'down' : 'up'} size={11} />}
        <Icon name="chevronDown" size={11} />
      </button>
      {open && (
        <div className="fmenu" role="listbox" aria-label="Ordenar destinos">
          <div className="fh">Ordenar por</div>
          {sortKeys.map(k => (
            <button key={k.key} role="option" aria-selected={value.key === k.key}
              onClick={() => { onChange({ ...value, key: k.key }); setOpen(false); }}>
              <span className="fi"><Icon name={k.icon} size={13} /></span>
              <span className="fl">{k.label}</span>
              <b />
              <span className="fc">{value.key === k.key && <Icon name="check" size={12} />}</span>
            </button>
          ))}
          {current.directed && <>
            <div className="fh">Sentido</div>
            {([false, true] as const).map(desc => (
              <button key={String(desc)} role="option" aria-selected={value.desc === desc} onClick={() => onChange({ ...value, desc })}>
                <span className="fi"><Icon name={desc ? 'down' : 'up'} size={13} /></span>
                <span className="fl">{desc ? 'Descendente' : 'Ascendente'}</span>
                <b />
                <span className="fc">{value.desc === desc && <Icon name="check" size={12} />}</span>
              </button>
            ))}
          </>}
          {current.key === 'manual' && <div className="fnote">Arrastra con {altKey} pulsada un destino (o los seleccionados) para colocarlo. También {altKey}+↑ / {altKey}+↓.</div>}
        </div>
      )}
    </div>
  );
}
