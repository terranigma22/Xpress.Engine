import { api, formatBytes, type AppSettings, type Device, type StructureMode } from '../api';
import { Icon } from '../icons';
import { kindIcon, structureCategories, structureOf, structures } from '../model';

/** Dispositivos detectados (los externos se activan solos) y la estructura por categoría. */
export function SettingsView({ devices, settings, onSave, fail }: {
  devices: Device[];
  settings?: AppSettings;
  onSave: (change: Partial<AppSettings>) => void;
  fail: (e: unknown) => void;
}) {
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

      {settings && <>
        <h2 className="sp">Estructura</h2>
        <p className="mute">Dónde quedan los ficheros dentro de cada dispositivo. Cada categoría tiene la suya, como en el Copier.</p>
        <div className="devlist">
          {structureCategories.map(c => (
            <label className="dev" key={c.key}>
              <Icon name={c.icon} size={16} />
              <div className="dinfo">
                <span>{c.label}</span>
                <small>{structureOf(settings[c.key]).hint}</small>
              </div>
              <select value={settings[c.key]} onChange={e => onSave({ [c.key]: e.target.value as StructureMode })}>
                {structures.map(s => <option key={s.mode} value={s.mode}>{s.label}</option>)}
              </select>
            </label>
          ))}
          <label className="dev">
            <Icon name="folderStar" size={16} />
            <div className="dinfo">
              <span>Carpeta personalizada</span>
              <small>Hoy se usará: {settings.customFolderToday ?? settings.customFolder}</small>
            </div>
            <input className="txtin" key={settings.customFolder} defaultValue={settings.customFolder}
              onBlur={e => e.target.value !== settings.customFolder && onSave({ customFolder: e.target.value })}
              onKeyDown={e => e.key === 'Enter' && (e.target as HTMLInputElement).blur()} aria-label="Nombre de la carpeta personalizada" />
          </label>
          <label className="dev">
            <Icon name="clock" size={16} />
            <div className="dinfo">
              <span>Añadir la fecha a la carpeta personalizada</span>
              <small>Queda como «{settings.customFolder} (dd-mm-aaaa)», con la fecha del día</small>
            </div>
            <button className="switch" role="switch" aria-checked={settings.addDateToCustomFolder} aria-label="Añadir la fecha"
              onClick={e => { e.preventDefault(); onSave({ addDateToCustomFolder: !settings.addDateToCustomFolder }); }} />
          </label>
        </div>
        <p className="mute note">«Solo ficheros» en una tirada: el botón del documento en la barra de abajo, o Alt pulsada al soltar. Con Carpeta personalizada, los ficheros quedan sueltos dentro de esa carpeta.</p>
      </>}
    </div>
  );
}
