import { useEffect, useState } from 'react';
import { api } from './api';

/**
 * Poner o quitar el alias de un dispositivo (Pepe, Ana…). Con alias, Destinos y la página en vivo
 * enseñan el alias en lugar del nombre del disco. Se recuerda al volver a conectarlo.
 */
export function AliasDialog({ device, onDone, fail }: {
  device: { id: string; name: string; alias?: string | null };
  onDone: () => void;
  fail: (e: unknown) => void;
}) {
  const [alias, setAlias] = useState(device.alias ?? '');
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    const keys = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopImmediatePropagation(); onDone(); } };
    window.addEventListener('keydown', keys, true);
    return () => window.removeEventListener('keydown', keys, true);
  }, [onDone]);

  const save = (value: string | null) => {
    setBusy(true);
    api.setDeviceAlias(device.id, value?.trim() || null).then(onDone).catch(fail).finally(() => setBusy(false));
  };

  return (
    <div className="modal" role="presentation" onMouseDown={e => e.target === e.currentTarget && onDone()}>
      <div className="dialog" role="dialog" aria-modal="true" aria-label={`Alias de ${device.name}`}>
        <b>Alias de {device.name}</b>
        <p>Se muestra en lugar del nombre del disco, en Destinos y en la página en vivo.</p>
        <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} className="txtin" autoFocus
          value={alias} maxLength={40} placeholder="Por ejemplo, ANA" aria-label="Alias"
          onChange={e => setAlias(e.target.value.toLocaleUpperCase('es'))}
          onKeyDown={e => { if (e.key === 'Enter' && !busy) save(alias); }} />
        <div className="dbtns">
          {device.alias && <button className="dbtn" disabled={busy} onClick={() => save(null)}>Quitar alias</button>}
          <button className="dbtn" onClick={onDone}>Volver</button>
          <button className="dbtn primary" disabled={busy || alias.trim() === (device.alias ?? '')} onClick={() => save(alias)}>Guardar</button>
        </div>
      </div>
    </div>
  );
}
