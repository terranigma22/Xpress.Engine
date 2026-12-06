import { useEffect, useRef, useState } from 'react';
import type { AppSettings, StructureMode } from './api';
import { Icon } from './icons';
import { structureCategories, structureOf, structures, type StructureKey } from './model';

/**
 * Estructura por categoría en un desplegable: cerrado es un solo botón; abierto, un selector por
 * categoría (Discos y red, Memorias, Celulares) con lo que hace el modo elegido.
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
              <label className="srow" key={c.key}>
                <span className="scat"><Icon name={c.icon} size={14} />{c.label}</span>
                <select value={settings[c.key]} onChange={e => onChange(c.key, e.target.value as StructureMode)}>
                  {structures.map(m => <option key={m.mode} value={m.mode}>{m.label}</option>)}
                </select>
                <small>{s.hint}{folder}</small>
              </label>
            );
          })}
        </div>
      )}
    </div>
  );
}
