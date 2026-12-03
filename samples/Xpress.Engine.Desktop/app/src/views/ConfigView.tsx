import type { AppSettings, StructureMode } from '../api';
import { Icon, type IconName } from '../icons';
import { structureCategories, structureOf, structures } from '../model';

type BoolKey = 'unbufferedInternal' | 'unbufferedNetwork' | 'unbufferedExternal' | 'unbufferedMemory';

const writeRows: { key: BoolKey; icon: IconName; label: string; hint: string }[] = [
  { key: 'unbufferedInternal', icon: 'hdd', label: 'Discos internos y de arranque', hint: 'En un disco mecánico el búfer retrasa el fichero completo y le hace perder rendimiento con muchos ficheros seguidos' },
  { key: 'unbufferedNetwork', icon: 'net', label: 'Discos de red', hint: 'Como el Copier: sin búfer' },
  { key: 'unbufferedExternal', icon: 'disk', label: 'Discos externos', hint: 'Como el Copier: con búfer' },
  { key: 'unbufferedMemory', icon: 'usb', label: 'Memorias y celulares', hint: 'Como el Copier: con búfer' },
];

/** Configuración general: estructura por categoría y escritura sin búfer por tipo de dispositivo. */
export function ConfigView({ settings, onSave }: {
  settings?: AppSettings;
  onSave: (change: Partial<AppSettings>) => void;
}) {
  if (!settings) return <div className="page"><p className="mute">Cargando la configuración…</p></div>;

  return (
    <div className="page">
      <h2>Estructura</h2>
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

      <h2 className="sp">Escritura sin búfer</h2>
      <p className="mute">Escribir sin la caché del sistema, por tipo de dispositivo. Se aplica a los dispositivos que se conecten después de cambiarlo.</p>
      <div className="devlist">
        {writeRows.map(r => (
          <label className="dev" key={r.key}>
            <Icon name={r.icon} size={16} />
            <div className="dinfo">
              <span>{r.label}</span>
              <small>{r.hint}</small>
            </div>
            <button className="switch" role="switch" aria-checked={settings[r.key]} aria-label={`Sin búfer: ${r.label}`}
              onClick={e => { e.preventDefault(); onSave({ [r.key]: !settings[r.key] }); }} />
          </label>
        ))}
      </div>
    </div>
  );
}
