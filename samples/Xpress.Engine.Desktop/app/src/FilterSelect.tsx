import { useEffect, useRef, useState } from 'react';
import type { DeviceKind, TargetState, TargetView } from './api';
import { Icon, type IconName } from './icons';
import { counters, isWriter, kinds, matches, noFilter, stateColor, stateLabel, type DeviceFilter } from './model';

/**
 * Filtro múltiple (como el del Copier): tipos de dispositivo y estados.
 * Cerrado enseña el icono del filtro y cuántos destinos se ven; el tooltip dice qué está marcado.
 */
export function FilterSelect({ targets, readers, reading, value, onChange }: {
  targets: TargetView[];
  /** Cuántos lectores compartidos hay ahora. */
  readers: number;
  /** Destinos que se están leyendo (están en un volumen que se lee). */
  reading: ReadonlySet<number>;
  value: DeviceFilter;
  onChange: (f: DeviceFilter) => void;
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

  const active = [
    ...kinds.filter(k => value.kinds.includes(k.kind)).map(k => ({ icon: k.icon, label: k.label, color: undefined as string | undefined })),
    ...counters.filter(c => value.states.includes(c.state)).map(c => ({ icon: c.icon, label: stateLabel[c.state], color: stateColor[c.state] })),
    ...(value.readers ? [{ icon: 'reading' as IconName, label: 'Lectores', color: 'var(--ok)' as string | undefined }] : []),
    ...(value.writers ? [{ icon: 'copying' as IconName, label: 'Escritores', color: 'var(--accent)' as string | undefined }] : []),
  ];
  const shown = targets.filter(t => matches(t, value, reading)).length;
  const icon: IconName = active.length === 0 ? 'list' : active.length === 1 ? active[0].icon : 'filter';
  const color = active.length === 1 ? active[0].color : undefined;
  const tip = active.length === 0 ? 'Mostrar: todos' : `Mostrar: ${active.map(a => a.label).join(' o ')}`;
  const writers = targets.filter(isWriter).length;

  const toggleKind = (k: DeviceKind) => onChange({
    ...value, kinds: value.kinds.includes(k) ? value.kinds.filter(x => x !== k) : [...value.kinds, k],
  });
  const toggleState = (s: TargetState) => onChange({
    ...value, states: value.states.includes(s) ? value.states.filter(x => x !== s) : [...value.states, s],
  });

  return (
    <div className="fsel" ref={root}>
      <button className={`chip${active.length ? ' on' : ''}`} aria-haspopup="listbox" aria-expanded={open}
        data-tip={open ? undefined : tip} onClick={() => setOpen(o => !o)}>
        <span style={{ color }}><Icon name={icon} size={13} /></span>
        <b>{shown}</b>
        {active.length > 1 && <span className="fn">{active.length}</span>}
        <Icon name="chevronDown" size={11} />
      </button>
      {open && (
        <div className="fmenu" role="listbox" aria-multiselectable="true" aria-label="Filtrar destinos">
          <button role="option" aria-selected={active.length === 0} onClick={() => onChange(noFilter)}>
            <span className="fi"><Icon name="list" size={13} /></span>
            <span className="fl">Todos</span>
            <b>{targets.length}</b>
            <span className="fc">{active.length === 0 && <Icon name="check" size={12} />}</span>
          </button>
          <div className="fh">Tipo</div>
          <button role="option" aria-selected={value.kinds.length === 0} onClick={() => onChange({ ...value, kinds: [] })}>
            <span className="fi"><Icon name="devices" size={13} /></span>
            <span className="fl">Todos los tipos</span>
            <b>{targets.length}</b>
            <span className="fc">{value.kinds.length === 0 && <Icon name="check" size={12} />}</span>
          </button>
          {kinds.map(k => {
            const n = targets.filter(t => t.device?.kind === k.kind).length;
            const on = value.kinds.includes(k.kind);
            return (
              <button key={k.kind} role="option" aria-selected={on} className={n === 0 && !on ? 'empty' : ''} onClick={() => toggleKind(k.kind)}>
                <span className="fi"><Icon name={k.icon} size={13} /></span>
                <span className="fl">{k.label}</span>
                <b>{n}</b>
                <span className={`fbox${on ? ' on' : ''}`}>{on && <Icon name="check" size={10} />}</span>
              </button>
            );
          })}
          <div className="fh">Estado</div>
          {(() => {
            const all = value.states.length === 0 && !value.readers && !value.writers;
            return (
              <button role="option" aria-selected={all} onClick={() => onChange({ ...value, states: [], readers: false, writers: false })}>
                <span className="fi"><Icon name="list" size={13} /></span>
                <span className="fl">Todos los estados</span>
                <b>{targets.length}</b>
                <span className="fc">{all && <Icon name="check" size={12} />}</span>
              </button>
            );
          })()}
          {counters.map(c => {
            const n = targets.filter(t => t.state === c.state).length;
            const on = value.states.includes(c.state);
            return (
              <button key={c.state} role="option" aria-selected={on} className={n === 0 && !on ? 'empty' : ''} onClick={() => toggleState(c.state)}>
                <span className="fi" style={{ color: stateColor[c.state] }}><Icon name={c.icon} size={13} /></span>
                <span className="fl">{stateLabel[c.state]}</span>
                <b>{n}</b>
                <span className={`fbox${on ? ' on' : ''}`}>{on && <Icon name="check" size={10} />}</span>
              </button>
            );
          })}
          <button role="option" aria-selected={!!value.readers} className={readers === 0 && !value.readers ? 'empty' : ''}
            onClick={() => onChange({ ...value, readers: !value.readers })}>
            <span className="fi" style={{ color: 'var(--ok)' }}><Icon name="reading" size={13} /></span>
            <span className="fl">Lectores</span>
            <b>{readers}</b>
            <span className={`fbox${value.readers ? ' on' : ''}`}>{value.readers && <Icon name="check" size={10} />}</span>
          </button>
          <button role="option" aria-selected={!!value.writers} className={writers === 0 && !value.writers ? 'empty' : ''}
            onClick={() => onChange({ ...value, writers: !value.writers })}>
            <span className="fi" style={{ color: 'var(--accent)' }}><Icon name="copying" size={13} /></span>
            <span className="fl">Escritores</span>
            <b>{writers}</b>
            <span className={`fbox${value.writers ? ' on' : ''}`}>{value.writers && <Icon name="check" size={10} />}</span>
          </button>
        </div>
      )}
    </div>
  );
}
