import { useEffect, useState } from 'react';
import { api, formatBytes, type Device } from '../api';
import { Icon } from '../icons';
import { KindMenuItems } from '../KindMenu';
import { deviceDescription, kindIcon } from '../model';

/** Dispositivos detectados (los externos se activan solos) y sus interruptores. Clic derecho: cambiar el tipo. */
export function SettingsView({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  const [menu, setMenu] = useState<{ x: number; y: number; device: Device } | null>(null);
  useEffect(() => {
    if (!menu) return;
    const close = () => setMenu(null);
    window.addEventListener('click', close);
    window.addEventListener('blur', close);
    return () => { window.removeEventListener('click', close); window.removeEventListener('blur', close); };
  }, [menu]);

  return (
    <div className="page">
      <h2>Dispositivos</h2>
      <p className="mute">Las memorias y discos externos se activan solos al conectarlos. Este equipo solo si lo activas. Clic derecho para cambiar el tipo de un dispositivo.</p>
      <div className="devlist">
        {devices.map(d => (
          <div className="dev" key={d.root} title={d.model ? `${d.root} · ${d.model}` : d.root}
            onContextMenu={e => {
              e.preventDefault();
              setMenu({ x: Math.min(e.clientX, window.innerWidth - 190), y: Math.max(4, Math.min(e.clientY, window.innerHeight - 240)), device: d });
            }}>
            <Icon name={kindIcon(d.kind)} size={16} />
            <div className="dinfo">
              <span>{d.name}</span>
              <small>{deviceDescription(d)} · {formatBytes(d.freeBytes)} libres de {formatBytes(d.totalBytes)}{d.isSystem ? ' · carpeta personal' : ''}</small>
            </div>
            <button className="switch" role="switch" aria-checked={d.targetId != null} aria-label={`Usar ${d.name} como destino`}
              disabled={d.targetId != null} data-tip={d.targetId != null ? 'Es destino' : 'Usar como destino'}
              onClick={() => api.addTarget(d.root).catch(fail)} />
          </div>
        ))}
      </div>
      {menu && (
        <div className="menu" style={{ left: menu.x, top: menu.y }} role="menu" onClick={e => e.stopPropagation()}>
          <KindMenuItems device={menu.device} onDone={() => setMenu(null)} fail={fail} />
        </div>
      )}
    </div>
  );
}
