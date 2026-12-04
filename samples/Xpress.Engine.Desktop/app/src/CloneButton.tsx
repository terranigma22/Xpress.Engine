import { useEffect, useRef } from 'react';
import { formatBytes, type TargetView } from './api';
import { Icon } from './icons';
import { deviceIcon, deviceName } from './model';

/**
 * «Clonar lista»: los seleccionados reciben lo que tiene otro dispositivo (lo copiado y lo que tiene
 * en cola), en la misma ruta y leído de los originales. Un icono; al pulsarlo, de quién clonar.
 */
export function CloneButton({ targets, selection, open, onOpen, onClone }: {
  targets: TargetView[];
  selection: number[];
  open: boolean;
  onOpen: (open: boolean) => void;
  onClone: (fromId: number) => void;
}) {
  const root = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) onOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') onOpen(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [open, onOpen]);

  const sources = targets.filter(t => t.filesTotal > 0 && !selection.includes(t.id));
  const n = selection.length;
  return (
    <div className="msel" ref={root}>
      <button className="ib" disabled={n === 0} aria-haspopup="menu" aria-expanded={open} aria-label="Clonar lista"
        data-tip={open ? undefined : n ? `Clonar lista a ${n === 1 ? 'el seleccionado' : `los ${n} seleccionados`}\nReciben lo que tiene otro dispositivo, en la misma carpeta` : 'Clonar lista (selecciona antes los que la recibirán)'}
        data-tip-up="" onClick={() => onOpen(!open)}>
        <Icon name="clone" size={15} />
      </button>
      {open && (
        <div className="mmenu left" role="menu" aria-label="Clonar desde">
          <div className="mhead">Clonar desde…</div>
          {sources.length === 0 && <div className="mempty">Ningún otro dispositivo tiene ficheros en esta sesión.</div>}
          {sources.map(t => (
            <button key={t.id} role="menuitem" onClick={() => { onClone(t.id); onOpen(false); }}>
              <Icon name={deviceIcon(t)} size={14} />
              <span><b>{deviceName(t)}</b><small>{t.filesTotal} fichero{t.filesTotal === 1 ? '' : 's'} · {formatBytes(t.bytesTotal)}</small></span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
