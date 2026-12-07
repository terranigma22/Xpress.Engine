import { useEffect, useRef, useState } from 'react';
import type { AppSettings, StructureMode } from './api';
import { Icon } from './icons';
import { structureCategories, structureOf, structures, type StructureKey } from './model';

/**
 * Estructura por categoría en un desplegable: cerrado es un solo botón; abierto, una fila de modos
 * (un clic) por categoría (Discos y red, Memorias, Celulares y tablets) con lo que hace el modo elegido.
 */
export function StructureButtons({ settings, onChange }: {
  settings?: AppSettings;
  onChange: (key: StructureKey, mode: StructureMode) => void;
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

  if (!settings) return null;
  const summary = structureCategories.map(c => `${c.label}\t${structureOf(settings[c.key]).label}`).join('\n');

  return (
    <div className="ssel" ref={root}>
      <button className={`folder${open ? ' editing' : ''}`} aria-haspopup="dialog" aria-expanded={open}
        data-tip={open ? undefined : `Estructura\n${summary}`} data-tip-up="" onClick={() => setOpen(o => !o)}>
        {structureCategories.map(c => (
          <span className="spair" key={c.key}>
            <span className="scat-i"><Icon name={c.icon} size={11} /></span>
            <Icon name={structureOf(settings[c.key]).icon} size={14} />
          </span>
        ))}
        <Icon name="chevronDown" size={12} />
      </button>
      {open && (
        <div className="smenu" role="dialog" aria-label="Estructura por categoría">
          {structureCategories.map(c => {
            const s = structureOf(settings[c.key]);
            const folder = s.mode === 'customFolder' ? ` · ${settings.customFolderToday ?? settings.customFolder}` : '';
            return (
              <div className="srow" key={c.key}>
                <span className="scat"><Icon name={c.icon} size={14} />{c.label}</span>
                <div className="sseg" role="radiogroup" aria-label={`Estructura: ${c.label}`}>
                  {structures.map(m => (
                    <button key={m.mode} type="button" role="radio" aria-checked={m.mode === s.mode} aria-label={m.label}
                      className={m.mode === s.mode ? 'on' : ''} data-tip={`${m.label}\n${m.hint}`}
                      onClick={() => m.mode !== s.mode && onChange(c.key, m.mode)}>
                      <Icon name={m.icon} size={14} />
                    </button>
                  ))}
                </div>
                <small><b>{s.label}</b> · {s.hint}{folder}</small>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
