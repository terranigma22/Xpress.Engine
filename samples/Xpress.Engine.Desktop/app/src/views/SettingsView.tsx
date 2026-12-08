import { useEffect, useState } from 'react';
import { api, type Device, type IndexDepthMode, type NetworkShare } from '../api';
import { Icon } from '../icons';
import { AliasDialog } from '../AliasDialog';
import { KindMenuItems } from '../KindMenu';
import { deviceDescription, kindIcon } from '../model';

/**
 * Dispositivos, como en la configuración del Copier: una fila por dispositivo y una casilla por
 * opción. «Visible»: sale en Destinos y recibe copias. «Eliminar»: el explorador puede borrar en él.
 * «Indexar»: el explorador conoce ese dispositivo por adelantado; cuánto se indexa se elige por
 * categoría en Configuración › Indexado. Clic derecho: alias y tipo.
 */
export function SettingsView({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  const [menu, setMenu] = useState<{ x: number; y: number; device: Device } | null>(null);
  const [aliasFor, setAliasFor] = useState<Device | null>(null);
  // Lo marcado se ve al instante, sin esperar a la siguiente lectura de dispositivos.
  const [pending, setPending] = useState<Record<string, boolean>>({});
  useEffect(() => {
    if (!menu) return;
    const close = () => setMenu(null);
    window.addEventListener('click', close);
    window.addEventListener('blur', close);
    return () => { window.removeEventListener('click', close); window.removeEventListener('blur', close); };
  }, [menu]);

  const visible = (d: Device) => pending[d.id] ?? d.visible;
  const setVisible = (list: Device[], value: boolean) => {
    setPending(p => ({ ...p, ...Object.fromEntries(list.map(d => [d.id, value])) }));
    // Lo marcado se queda tal cual: si se soltara al responder, la lectura de dispositivos (que va
    // un poco por detrás) lo devolvería al valor anterior un instante y parpadearía.
    api.setDevicesVisible(list.map(d => d.id), value).catch(e => {
      setPending(p => { const next = { ...p }; list.forEach(d => delete next[d.id]); return next; });
      fail(e);
    });
  };
  // «Eliminar»: desde el explorador se puede borrar en él.
  const [pendingDelete, setPendingDelete] = useState<Record<string, boolean>>({});
  const canDelete = (d: Device) => pendingDelete[d.id] ?? d.canDelete;
  const setCanDelete = (list: Device[], value: boolean) => {
    setPendingDelete(p => ({ ...p, ...Object.fromEntries(list.map(d => [d.id, value])) }));
    api.setDevicesCanDelete(list.map(d => d.id), value).catch(e => {
      setPendingDelete(p => { const next = { ...p }; list.forEach(d => delete next[d.id]); return next; });
      fail(e);
    });
  };
  const deletable = devices.filter(canDelete).length;
  const allDelete = devices.length > 0 && deletable === devices.length;
  const shown = devices.filter(visible).length;
  const all = devices.length > 0 && shown === devices.length;

  // «Indexar»: el explorador conoce el dispositivo por adelantado. Solo sí o no; la profundidad se
  // elige por categoría en Configuración › Indexado.
  const [pendingIndex, setPendingIndex] = useState<Record<string, boolean>>({});
  const indexing = (d: Device) => pendingIndex[d.id] ?? d.indexDepth !== 'off';
  const setIndex = (list: Device[], on: boolean) => {
    setPendingIndex(p => ({ ...p, ...Object.fromEntries(list.map(d => [d.id, on])) }));
    // Al encender, cada uno usa la profundidad de su categoría (la raíz si su categoría no indexa).
    // El servidor solo guarda un override si difiere, así que se manda una vez por profundidad.
    const groups = new Map<IndexDepthMode, Device[]>();
    for (const d of list) {
      const depth = on ? (d.indexCategory === 'off' ? 'root' : d.indexCategory) : 'off';
      groups.set(depth, [...(groups.get(depth) ?? []), d]);
    }
    for (const [depth, group] of groups)
      api.setDevicesIndex(group.map(d => d.id), depth).catch(e => {
        setPendingIndex(p => { const next = { ...p }; group.forEach(d => delete next[d.id]); return next; });
        fail(e);
      });
  };
  // Cómo va el índice, sin esperar al disco: se enseña al pasar por encima.
  const indexTip = (d: Device) => {
    if (!indexing(d)) return 'Sin índice';
    if (!d.index || d.index.depth === 'off') return 'Preparando…';
    return d.index.complete
      ? `${d.index.folders} ${d.index.folders === 1 ? 'carpeta' : 'carpetas'}`
      : `${d.index.folders} · ${d.index.pending} por leer`;
  };
  const indexCount = devices.filter(indexing).length;
  const allIndex = devices.length > 0 && indexCount === devices.length;

  return (
    <div className="page wide">
      <h2>Dispositivos</h2>
      <p className="mute">Los visibles salen en Destinos y reciben copias. Un dispositivo oculto no se usa hasta que lo vuelvas a marcar; se recuerda al volver a conectarlo. «Eliminar» deja borrar desde el explorador de la app. «Indexar» hace que el explorador conozca ese dispositivo por adelantado; cuánto se indexa se elige por categoría en Configuración. Clic derecho para cambiar el tipo.</p>
      <table className="devtable">
        <colgroup><col /><col className="c-check" /><col className="c-check" /><col className="c-index" /></colgroup>
        <thead>
          <tr>
            <th>Dispositivo</th>
            <th className="c vis" data-tip={all ? 'Ocultar todos' : 'Mostrar todos'}>
              <span>Visible</span>
              <input type="checkbox" className="bigchk" checked={all} ref={el => { if (el) el.indeterminate = shown > 0 && !all; }}
                aria-label={all ? 'Ocultar todos' : 'Mostrar todos'} onChange={() => setVisible(devices, !all)} />
            </th>
            <th className="c vis" data-tip={allDelete ? 'No dejar eliminar en ninguno' : 'Dejar eliminar en todos'} data-tip-end="">
              <span>Eliminar</span>
              <input type="checkbox" className="bigchk" checked={allDelete} ref={el => { if (el) el.indeterminate = deletable > 0 && !allDelete; }}
                aria-label={allDelete ? 'No dejar eliminar en ninguno' : 'Dejar eliminar en todos'} onChange={() => setCanDelete(devices, !allDelete)} />
            </th>
            <th className="c vis" data-tip={allIndex ? 'No indexar ninguno' : 'Indexar todos (con la profundidad de su categoría)'} data-tip-end="">
              <span>Indexar</span>
              <input type="checkbox" className="bigchk" checked={allIndex} ref={el => { if (el) el.indeterminate = indexCount > 0 && !allIndex; }}
                aria-label={allIndex ? 'No indexar ninguno' : 'Indexar todos'} onChange={() => setIndex(devices, !allIndex)} />
            </th>
          </tr>
        </thead>
        <tbody>
          {devices.map(d => (
            <tr key={d.id} className={visible(d) ? '' : 'off'} title={d.model ? `${d.root} · ${d.model}` : d.root}
              onClick={() => setVisible([d], !visible(d))}
              onContextMenu={e => {
                e.preventDefault();
                setMenu({ x: Math.min(e.clientX, window.innerWidth - 190), y: Math.max(4, Math.min(e.clientY, window.innerHeight - 240)), device: d });
              }}>
              <td>
                <div className="devname">
                  <Icon name={kindIcon(d.kind)} size={20} />
                  <div>
                    <b>{d.alias || d.name}</b>
                    <small>{d.alias ? `${d.name} · ` : ''}{deviceDescription(d)}{d.isSystem ? ' · carpeta personal' : ''}</small>
                  </div>
                </div>
              </td>
              <td className="c">
                <input type="checkbox" className="bigchk" checked={visible(d)} aria-label={`${d.name} visible`}
                  onClick={e => e.stopPropagation()} onChange={() => setVisible([d], !visible(d))} />
              </td>
              <td className="c" onClick={e => { e.stopPropagation(); setCanDelete([d], !canDelete(d)); }}>
                <input type="checkbox" className="bigchk" checked={canDelete(d)} aria-label={`Eliminar en ${d.name} desde el explorador`}
                  onClick={e => e.stopPropagation()} onChange={() => setCanDelete([d], !canDelete(d))} />
              </td>
              <td className="c" onClick={e => e.stopPropagation()} data-tip={indexTip(d)} data-tip-end="">
                <input type="checkbox" className="bigchk" checked={indexing(d)} aria-label={`Indexar ${d.name}`}
                  onChange={() => setIndex([d], !indexing(d))} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <NetworkShares fail={fail} />
      {menu && (
        <div className="menu" style={{ left: menu.x, top: menu.y }} role="menu" onClick={e => e.stopPropagation()}>
          <button role="menuitem" onClick={() => { setAliasFor(menu.device); setMenu(null); }}>
            <Icon name="edit" size={13} />{menu.device.alias ? 'Cambiar alias…' : 'Poner alias…'}
          </button>
          <hr />
          <KindMenuItems device={menu.device} onDone={() => setMenu(null)} fail={fail} />
        </div>
      )}
      {aliasFor && <AliasDialog device={aliasFor} onDone={() => setAliasFor(null)} fail={fail} />}
    </div>
  );
}

/**
 * Carpetas de red que no son una unidad del sistema (\\servidor\recurso, o un recurso ya
 * montado). Mientras responden salen arriba como dispositivos de red; si se caen, su destino
 * queda desconectado y sigue al volver.
 */
function NetworkShares({ fail }: { fail: (e: unknown) => void }) {
  const [shares, setShares] = useState<NetworkShare[]>([]);
  const [path, setPath] = useState('');
  const [busy, setBusy] = useState(false);
  const isWindows = navigator.userAgent.includes('Windows');
  const [dragging, setDragging] = useState(false);

  // Arrastrar carpetas a esta página las registra (más simple que escribir la ruta). La ventana
  // recibe el arrastre y lo pasa aquí.
  useEffect(() => {
    const drag = (e: Event) => setDragging((e as CustomEvent<boolean>).detail);
    const drop = (e: Event) => {
      setDragging(false);
      const paths = (e as CustomEvent<string[]>).detail;
      void (async () => {
        for (const p of paths) {
          try { setShares(await api.addNetworkShare(p)); } catch (err) { fail(err); }
        }
      })();
    };
    window.addEventListener('xpress:share-drag', drag);
    window.addEventListener('xpress:share-drop', drop);
    return () => { window.removeEventListener('xpress:share-drag', drag); window.removeEventListener('xpress:share-drop', drop); };
  }, [fail]);

  useEffect(() => {
    let alive = true;
    const load = () => api.networkShares().then(s => { if (alive) setShares(s); }).catch(() => { /* el servidor ya avisa en el registro */ });
    load();
    const timer = window.setInterval(load, 3000);
    return () => { alive = false; window.clearInterval(timer); };
  }, []);

  const add = () => {
    const clean = path.trim();
    if (!clean || busy) return;
    setBusy(true);
    api.addNetworkShare(clean).then(s => { setShares(s); setPath(''); }).catch(fail).finally(() => setBusy(false));
  };

  return (
    <section className={`netshares${dragging ? ' dropping' : ''}`}>
      <h2 className="sp">Carpetas de red</h2>
      <p className="mute">Una carpeta compartida en otro equipo o un NAS, como destino. Arrastra la carpeta a esta página o escribe su ruta. Se revisa cada pocos segundos: si deja de responder, su destino queda desconectado y continúa solo cuando vuelve, sin gastar reintentos.</p>
      <form className="netadd" onSubmit={e => { e.preventDefault(); add(); }}>
        <input className="txtin" value={path} onChange={e => setPath(e.target.value)} disabled={busy}
          autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false}
          placeholder={isWindows ? '\\\\servidor\\recurso' : '/Volumes/recurso'} aria-label="Ruta de la carpeta de red" />
        <button type="submit" className="chip" disabled={!path.trim() || busy}><Icon name="net" size={14} />Añadir carpeta de red</button>
      </form>
      {shares.length > 0 && (
        <ul className="netlist">
          {shares.map(s => (
            <li key={s.path}>
              <span className={`dot ${s.online ? 'ok' : s.checkedUtc ? 'bad' : 'mute'}`} aria-hidden="true">●</span>
              <span className="p" title={s.path}>{s.path}</span>
              <span className="mute">{s.online ? 'Responde' : s.checkedUtc ? (s.error ?? 'No responde') : 'Revisando…'}</span>
              <button className="chip" aria-label={`Quitar ${s.path}`} data-tip="Quitar de la lista. Lo copiado se queda en la carpeta."
                onClick={() => api.removeNetworkShare(s.path).then(setShares).catch(fail)}><Icon name="x" size={12} />Quitar</button>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
