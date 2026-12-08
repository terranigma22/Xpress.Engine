import { useEffect, useRef, useState } from 'react';
import type { DropMode } from './api';
import { Icon } from './icons';
import { modes } from './ModeButton';

/** Lo soltado con el botón derecho: dónde, cómo estaba la próxima tirada y qué hacer al elegir. */
export interface DropAsk {
  x: number;
  y: number;
  count: number;
  /** En la página de otro equipo, su nombre: allí solo se copia. */
  peer?: string;
  mode: DropMode;
  only: boolean;
  run: (mode: DropMode, only: boolean) => void;
}

/**
 * La ventanita junto al cursor al soltar con el botón derecho: qué hacer con esta tirada (Copiar,
 * Mover, Eliminar diferencias, Espejo o Sincronizar) y «Solo ficheros». Sale marcado lo puesto para
 * la próxima tirada. Escape o un clic fuera la cierran sin hacer nada.
 */
export function DropChoice({ ask, onClose }: { ask: DropAsk; onClose: () => void }) {
  const [only, setOnly] = useState(ask.only);
  const root = useRef<HTMLDivElement>(null);
  const [pos, setPos] = useState({ left: ask.x, top: ask.y });
  const offered = ask.peer ? modes.filter(m => m.mode === 'copy') : modes;
  const current = offered.some(m => m.mode === ask.mode) ? ask.mode : 'copy';

  // Que quepa en la ventana.
  useEffect(() => {
    const r = root.current?.getBoundingClientRect();
    if (!r) return;
    setPos({
      left: Math.max(4, Math.min(ask.x, window.innerWidth - r.width - 4)),
      top: Math.max(4, Math.min(ask.y, window.innerHeight - r.height - 4)),
    });
    root.current?.querySelector<HTMLButtonElement>('button.cur')?.focus();
  }, [ask.x, ask.y]);

  useEffect(() => {
    const close = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) onClose(); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopPropagation(); onClose(); } };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc, true);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc, true); };
  }, [onClose]);

  const pick = (mode: DropMode) => { onClose(); ask.run(mode, only); };
  return (
    <div className="mmenu dropchoice" role="menu" ref={root} style={{ left: pos.left, top: pos.top }}
      aria-label={`Qué hacer con ${ask.count === 1 ? 'lo soltado' : `los ${ask.count} soltados`}`}>
      <div className="mhead">{ask.peer ? `A ${ask.peer}: ` : ''}{ask.count === 1 ? 'Lo soltado' : `${ask.count} elementos`}</div>
      {offered.map(m => (
        <button key={m.mode} role="menuitem" className={m.mode === current ? 'cur' : ''} onClick={() => pick(m.mode)}>
          <Icon name={m.icon} size={14} />
          <span><b>{m.label}</b><small>{m.hint}</small></span>
        </button>
      ))}
      <hr />
      <label className="dcheck" data-tip="Copia solo los ficheros, sin sus carpetas">
        <input type="checkbox" checked={only} onChange={e => setOnly(e.target.checked)} />Solo ficheros
      </label>
      <button role="menuitem" onClick={onClose}><Icon name="x" size={14} /><span><b>Cancelar</b></span></button>
    </div>
  );
}
