import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { Icon, type IconName } from './icons';

export type DropdownOption<T extends string | number> = { value: T; label: string; icon?: IconName; hint?: string };

/**
 * Desplegable de una sola opción con el mismo aspecto que los menús de Destinos (chip + menú),
 * en lugar del <select> del sistema, que cambia de aspecto en cada plataforma.
 */
export function Dropdown<T extends string | number>({ value, options, onChange, label, align = 'right' }: {
  value: T;
  options: DropdownOption<T>[];
  onChange: (value: T) => void;
  /** Nombre accesible del desplegable. */
  label: string;
  align?: 'left' | 'right';
}) {
  const [open, setOpen] = useState(false);
  const [up, setUp] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const menu = useRef<HTMLDivElement>(null);

  // Cerca del borde de abajo (p. ej. en el panel de la barra inferior), el menú se abre hacia arriba.
  useLayoutEffect(() => {
    if (!open || !root.current || !menu.current) { setUp(false); return; }
    const below = window.innerHeight - root.current.getBoundingClientRect().bottom;
    setUp(below < menu.current.offsetHeight + 8 && root.current.getBoundingClientRect().top > below);
  }, [open]);
  const current = options.find(o => o.value === value);

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) setOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); setOpen(false); } };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc, true);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc, true); };
  }, [open]);

  const pick = (v: T) => { setOpen(false); if (v !== value) onChange(v); };

  return (
    <div className="fsel dropdown" ref={root}>
      <button type="button" className="chip" aria-haspopup="listbox" aria-expanded={open} aria-label={`${label}: ${current?.label ?? ''}`}
        onClick={e => { e.preventDefault(); setOpen(o => !o); }}>
        {current?.icon && <Icon name={current.icon} size={13} />}
        <b>{current?.label ?? String(value)}</b>
        <Icon name="chevronDown" size={11} />
      </button>
      {open && (
        <div ref={menu} className={`fmenu${align === 'right' ? ' right' : ''}${up ? ' up' : ''}`} role="listbox" aria-label={label}>
          {options.map(o => (
            <button key={String(o.value)} type="button" role="option" aria-selected={o.value === value} data-tip={o.hint}
              onClick={e => { e.preventDefault(); pick(o.value); }}>
              <span className="fi">{o.icon && <Icon name={o.icon} size={13} />}</span>
              <span className="fl">{o.label}</span>
              <b />
              <span className="fc">{o.value === value && <Icon name="check" size={12} />}</span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
