import { useEffect, useRef, useState } from 'react';
import type { DropMode } from './api';
import { Icon, type IconName } from './icons';

/** Los modos de una tirada, con su explicación: los del botón y los de la ventanita del botón derecho. */
export const modes: { mode: DropMode; icon: IconName; label: string; hint: string }[] = [
  { mode: 'copy', icon: 'modeCopy', label: 'Copiar', hint: 'Copia lo tirado; no borra nada' },
  { mode: 'move', icon: 'modeMove', label: 'Mover', hint: 'Copia lo tirado y quita el origen cuando todos los destinos lo tienen (papelera o borrado, en Configuración › General)' },
  { mode: 'differences', icon: 'modeDiff', label: 'Eliminar diferencias', hint: 'Borra del destino lo que no está en lo tirado, sin copiar' },
  { mode: 'mirror', icon: 'modeMirror', label: 'Espejo', hint: 'Borra lo que sobra y copia lo que falta' },
  { mode: 'sync', icon: 'modeSync', label: 'Sincronizar', hint: 'Como Espejo, pero lo que está en otra carpeta se mueve' },
];

/** Qué hace la próxima tirada: un icono; al pulsarlo, los modos. Vuelve a Copiar tras cada tirada. */
export function ModeButton({ value, onChange }: { value: DropMode; onChange: (m: DropMode) => void }) {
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

  const current = modes.find(m => m.mode === value) ?? modes[0];
  return (
    <div className="msel" ref={root}>
      <button className={`ib${value !== 'copy' ? ' on' : ''}`} aria-haspopup="menu" aria-expanded={open}
        aria-label={`Próxima tirada: ${current.label}`}
        data-tip={open ? undefined : `Próxima tirada: ${current.label}\n${current.hint}${value !== 'copy' ? '\n(vale para una tirada)' : ''}`}
        data-tip-end="" onClick={() => setOpen(o => !o)}>
        <Icon name={current.icon} size={15} />
      </button>
      {open && (
        <div className="mmenu down" role="menu">
          {modes.map(m => (
            <button key={m.mode} role="menuitemradio" aria-checked={m.mode === value} className={m.mode === value ? 'cur' : ''}
              onClick={() => { onChange(m.mode); setOpen(false); }}>
              <Icon name={m.icon} size={14} />
              <span><b>{m.label}</b><small>{m.hint}</small></span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
