import { useEffect, useState } from 'react';
import { api, formatBytes, type Device } from '../api';
import { Icon } from '../icons';
import { KindMenuItems } from '../KindMenu';
import { deviceDescription, kindIcon } from '../model';

/**
 * Dispositivos, como en la configuración del Copier: una fila por dispositivo y una casilla por
 * opción. «Visible»: sale en Destinos y recibe copias. «Eliminar»: el explorador puede borrar en él. Clic derecho: cambiar el tipo.
 */
export function SettingsView({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  const [menu, setMenu] = useState<{ x: number; y: number; device: Device } | null>(null);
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

  return (
    <div className="page wide">
      <h2>Dispositivos</h2>
      <p className="mute">Los visibles salen en Destinos y reciben copias. Un dispositivo oculto no se usa hasta que lo vuelvas a marcar; se recuerda al volver a conectarlo. «Eliminar» deja borrar desde el explorador de la app. Clic derecho para cambiar el tipo.</p>
      <table className="devtable">
        <colgroup><col /><col className="c-free" /><col className="c-check" /><col className="c-check" /></colgroup>
        <thead>
          <tr>
            <th>Dispositivo</th>
            <th className="r">Libre</th>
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
                    <b>{d.name}</b>
                    <small>{deviceDescription(d)}{d.isSystem ? ' · carpeta personal' : ''}</small>
                  </div>
                </div>
              </td>
              <td className="r">{formatBytes(d.freeBytes)}<small> de {formatBytes(d.totalBytes)}</small></td>
              <td className="c">
                <input type="checkbox" className="bigchk" checked={visible(d)} aria-label={`${d.name} visible`}
                  onClick={e => e.stopPropagation()} onChange={() => setVisible([d], !visible(d))} />
              </td>
              <td className="c" onClick={e => { e.stopPropagation(); setCanDelete([d], !canDelete(d)); }}>
                <input type="checkbox" className="bigchk" checked={canDelete(d)} aria-label={`Eliminar en ${d.name} desde el explorador`}
                  onClick={e => e.stopPropagation()} onChange={() => setCanDelete([d], !canDelete(d))} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {menu && (
        <div className="menu" style={{ left: menu.x, top: menu.y }} role="menu" onClick={e => e.stopPropagation()}>
          <KindMenuItems device={menu.device} onDone={() => setMenu(null)} fail={fail} />
        </div>
      )}
    </div>
  );
}
