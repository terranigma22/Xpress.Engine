import { useEffect, useRef, useState } from 'react';
import { Icon } from './icons';
import type { ViewKind } from './model';

const views: { kind: ViewKind; icon: 'rows' | 'list' | 'grid'; label: string; hint: string }[] = [
  { kind: 'detailed', icon: 'rows', label: 'Detallada', hint: 'Dos líneas por dispositivo' },
  { kind: 'compact', icon: 'list', label: 'Compacta', hint: 'Una línea: caben más' },
  { kind: 'tiles', icon: 'grid', label: 'Casilleros', hint: 'Un recuadro por dispositivo' },
];

/** Vista de la lista: un icono, el de la vista actual; al pulsarlo, las demás. */
export function ViewButton({ value, onChange }: { value: ViewKind; onChange: (v: ViewKind) => void }) {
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

  const current = views.find(v => v.kind === value) ?? views[0];
  return (
    <div className="msel" ref={root}>
      <button className="ib" aria-haspopup="menu" aria-expanded={open} aria-label={`Vista: ${current.label}`}
        data-tip={open ? undefined : `Vista: ${current.label}`} data-tip-end="" onClick={() => setOpen(o => !o)}>
        <Icon name={current.icon} size={15} />
      </button>
      {open && (
        <div className="mmenu down views" role="menu" aria-label="Vista">
          {views.map(v => (
            <button key={v.kind} role="menuitemradio" aria-checked={v.kind === value} className={v.kind === value ? 'cur' : ''}
              onClick={() => { onChange(v.kind); setOpen(false); }}>
              <Icon name={v.icon} size={14} />
              <span><b>{v.label}</b><small>{v.hint}</small></span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
