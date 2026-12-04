import { useEffect, useRef, useState } from 'react';
import { Icon, type IconName } from './icons';

export interface FilterOption<K extends string> {
  key: K;
  label: string;
  icon: IconName;
  count: number;
  /** Color del icono y el número (por ejemplo, rojo para errores si hay alguno). */
  tone?: 'bad' | 'warn' | 'ok';
}

/**
 * Filtro como botón desplegable: el botón dice lo que se ve y cuántos; al pulsarlo, todas las opciones
 * con su icono y su número. Cabe en una ventana estrecha (una fila de etiquetas no).
 */
export function FilterMenu<K extends string>({ value, options, onChange, label }: {
  value: K;
  options: FilterOption<K>[];
  onChange: (key: K) => void;
  /** Para lectores de pantalla: qué se filtra. */
  label: string;
}) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) setOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [open]);
  const current = options.find(o => o.key === value) ?? options[0];
  return (
    <div className="msel fsel fdrop" ref={root}>
      <button className="chip" aria-haspopup="menu" aria-expanded={open} aria-label={`${label}: ${current.label}`} onClick={() => setOpen(o => !o)}>
        <span className={current.tone ?? ''}><Icon name={current.icon} size={14} /></span>{current.label}
        <small className={`fcount ${current.tone ?? ''}`}>{current.count.toLocaleString('es')}</small>
        <Icon name="chevronDown" size={12} />
      </button>
      {open && (
        <div className="mmenu down left wmenu" role="menu" aria-label={label}>
          {options.map(o => (
            <button key={o.key} role="menuitemradio" aria-checked={o.key === value} className={o.key === value ? 'cur' : ''}
              onClick={() => { onChange(o.key); setOpen(false); }}>
              <span className={`ficon ${o.tone ?? ''}`}><Icon name={o.icon} size={14} /></span>
              <span><b>{o.label}</b></span>
              <small className={`fcount ${o.tone ?? ''}`}>{o.count.toLocaleString('es')}</small>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
