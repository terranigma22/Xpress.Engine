import { useEffect, useRef, useState } from 'react';
import type { DropMode } from './api';
import { Icon, type IconName } from './icons';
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
  /** `remove`: quitar del dispositivo lo tirado, como al soltar con ⌘/Ctrl. */
  run: (mode: DropMode, only: boolean, remove?: boolean) => void;
}

interface Choice {
  key: string;
  icon: IconName;
  label: string;
  short: string;
  hint: string;
  mode: DropMode;
  only: boolean;
  remove?: boolean;
  cur: boolean;
}

/**
 * La ventanita junto al cursor al soltar con el botón derecho: qué hacer con esta tirada. Arriba,
 * Copiar y Mover (con y sin carpetas) y Quitar lo tirado; debajo, los modos que borran. Sale
 * marcado lo puesto para la próxima tirada. Escape o un clic fuera la cierran sin hacer nada.
 */
export function DropChoice({ ask, onClose }: { ask: DropAsk; onClose: () => void }) {
  const root = useRef<HTMLDivElement>(null);
  const [pos, setPos] = useState({ left: ask.x, top: ask.y });
  const mode = (m: DropMode) => modes.find(x => x.mode === m)!;
  // Una línea corta bajo cada opción; lo largo, al pasar el ratón.
  const short: Record<string, string> = {
    copy: 'No borra nada', 'copy-only': 'Sin carpetas',
    move: 'Quita el origen al terminar', 'move-only': 'Sin carpetas; quita el origen',
    differences: 'Borra lo que sobra', mirror: 'Borra lo que sobra y copia lo que falta',
    sync: 'Como Espejo, moviendo lo cambiado de sitio',
  };
  const plain = (m: DropMode, only: boolean): Choice => {
    const d = mode(m);
    return only
      ? { key: `${m}-only`, icon: 'file', label: `${d.label} solo ficheros`, short: short[`${m}-only`], hint: 'Todo suelto, sin sus carpetas', mode: m, only: true, cur: ask.mode === m && ask.only }
      : { key: m, icon: d.icon, label: d.label, short: short[m], hint: d.hint, mode: m, only: false, cur: ask.mode === m && !ask.only };
  };
  const top: Choice[] = ask.peer
    ? [plain('copy', false), plain('copy', true)]
    : [plain('copy', false), plain('copy', true), plain('move', false), plain('move', true),
      { key: 'remove', icon: 'trash', label: 'Quitar lo tirado', short: 'Lo borra del destino', hint: 'Como soltar con ⌘/Ctrl: quita del dispositivo lo que es el mismo fichero (se confirma)', mode: 'copy', only: ask.only, remove: true, cur: false }];
  const erase: Choice[] = ask.peer ? [] : (['differences', 'mirror', 'sync'] as DropMode[])
    .map(m => ({ ...plain(m, false), only: ask.only, cur: ask.mode === m }));
  // Si lo puesto no está entre las opciones (otro equipo), sale marcado Copiar.
  if (![...top, ...erase].some(c => c.cur)) top[0].cur = true;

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

  const item = (c: Choice) => (
    <button key={c.key} role="menuitem" className={c.cur ? 'cur' : ''} data-tip={c.hint}
      onClick={() => { onClose(); ask.run(c.mode, c.only, c.remove); }}>
      <Icon name={c.icon} size={14} />
      <span><b>{c.label}</b><small>{c.short}</small></span>
    </button>
  );
  return (
    <div className="mmenu dropchoice" role="menu" ref={root} style={{ left: pos.left, top: pos.top }}
      aria-label={`Qué hacer con ${ask.count === 1 ? 'lo soltado' : `los ${ask.count} soltados`}`}>
      <div className="mhead">{ask.peer ? `A ${ask.peer}: ` : ''}{ask.count === 1 ? 'Lo soltado' : `${ask.count} elementos`}</div>
      {top.map(item)}
      {erase.length > 0 && <hr />}
      {erase.map(item)}
    </div>
  );
}
