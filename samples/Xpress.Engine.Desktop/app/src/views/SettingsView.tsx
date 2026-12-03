import { api, formatBytes, type Device } from '../api';
import { Icon } from '../icons';
import { kindIcon } from '../model';

/** Dispositivos detectados (los externos se activan solos) y sus interruptores. */
export function SettingsView({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  return (
    <div className="page">
      <h2>Dispositivos</h2>
      <p className="mute">Las memorias y discos externos se activan solos al conectarlos. Este equipo solo si lo activas.</p>
      <div className="devlist">
        {devices.map(d => (
          <div className="dev" key={d.root} title={d.root}>
            <Icon name={kindIcon(d.kind)} size={16} />
            <div className="dinfo">
              <span>{d.name}</span>
              <small>{formatBytes(d.freeBytes)} libres de {formatBytes(d.totalBytes)}{d.isSystem ? ' · carpeta personal' : ` · ${d.format}`}</small>
            </div>
            <button className="switch" role="switch" aria-checked={d.targetId != null} aria-label={`Usar ${d.name} como destino`}
              disabled={d.targetId != null} data-tip={d.targetId != null ? 'Es destino' : 'Usar como destino'}
              onClick={() => api.addTarget(d.root).catch(fail)} />
          </div>
        ))}
      </div>

    </div>
  );
}
