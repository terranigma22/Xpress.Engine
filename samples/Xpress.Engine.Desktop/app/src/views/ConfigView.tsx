import { useState } from 'react';
import { formatBytes, type AppSettings, type StructureMode } from '../api';
import { Icon, type IconName } from '../icons';
import { structureCategories, structureOf, structures } from '../model';

type BoolKey = 'unbufferedInternal' | 'unbufferedNetwork' | 'unbufferedExternal' | 'unbufferedMemory';

const writeRows: { key: BoolKey; icon: IconName; label: string; hint: string }[] = [
  { key: 'unbufferedInternal', icon: 'hdd', label: 'Discos internos y de arranque', hint: 'En un disco mecánico el búfer retrasa el fichero completo y le hace perder rendimiento con muchos ficheros seguidos' },
  { key: 'unbufferedNetwork', icon: 'net', label: 'Discos de red', hint: 'Como el Copier: sin búfer' },
  { key: 'unbufferedExternal', icon: 'disk', label: 'Discos externos', hint: 'Como el Copier: con búfer' },
  { key: 'unbufferedMemory', icon: 'usb', label: 'Memorias y celulares', hint: 'Como el Copier: con búfer' },
];

/** Pestañas de la configuración: cada una agrupa lo que afecta a lo mismo. */
const tabs = [
  { id: 'structure', icon: 'tree', label: 'Estructura', hint: 'Dónde quedan los ficheros' },
  { id: 'write', icon: 'hdd', label: 'Escritura', hint: 'Cómo se escribe en cada tipo de dispositivo' },
  { id: 'ram', icon: 'stack', label: 'Memoria', hint: 'Cuánta RAM usa la copia' },
] as const;
type Tab = typeof tabs[number]['id'];

/** Configuración general, agrupada en pestañas. */
export function ConfigView({ settings, onSave }: {
  settings?: AppSettings;
  onSave: (change: Partial<AppSettings>) => void;
}) {
  const [tab, setTab] = useState<Tab>(() => (localStorage.getItem('configTab') as Tab) || 'structure');
  const choose = (t: Tab) => { setTab(t); localStorage.setItem('configTab', t); };

  return (
    <div className="config">
      <div className="tabs" role="tablist" aria-label="Configuración">
        {tabs.map(t => (
          <button key={t.id} role="tab" aria-selected={tab === t.id} data-tip={t.hint} onClick={() => choose(t.id)}>
            <Icon name={t.icon} size={14} />{t.label}
          </button>
        ))}
      </div>
      {!settings
        ? <div className="page"><p className="mute">Cargando la configuración…</p></div>
        : tab === 'structure' ? <StructureTab settings={settings} onSave={onSave} />
        : tab === 'write' ? <WriteTab settings={settings} onSave={onSave} />
        : <RamTab settings={settings} onSave={onSave} />}
    </div>
  );
}

function StructureTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page" role="tabpanel">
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
    </div>
  );
}

function WriteTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page" role="tabpanel">
      <h2>Escritura sin búfer</h2>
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

function RamTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page" role="tabpanel">
      <h2>Memoria</h2>
      <p className="mute">Cómo reparte la RAM el lector entre los dispositivos que copian lo mismo.</p>
      <div className="devlist">
        <label className="dev">
          <Icon name="stack" size={16} />
          <div className="dinfo">
            <span>Limitar uso de la RAM por dispositivo</span>
            <small>Ningún dispositivo pasa de su parte de RAM, ni a mitad de un fichero. Usa menos memoria, pero un dispositivo lento frena más a los rápidos</small>
          </div>
          <button className="switch" role="switch" aria-checked={settings.limitRam} aria-label="Limitar uso de la RAM"
            onClick={e => { e.preventDefault(); onSave({ limitRam: !settings.limitRam }); }} />
        </label>
        {settings.limitRam && (
          <label className="dev">
            <Icon name="stack" size={16} />
            <div className="dinfo">
              <span>RAM por dispositivo</span>
              <small>Lo máximo que el lector adelanta a cada dispositivo antes de esperarlo</small>
            </div>
            <select value={settings.limitedRamMb} onChange={e => onSave({ limitedRamMb: Number(e.target.value) })} aria-label="RAM por dispositivo">
              {Array.from({ length: 16 }, (_, i) => (i + 1) * 256).map(mb => <option key={mb} value={mb}>{formatBytes(mb * 1024 * 1024)}</option>)}
            </select>
          </label>
        )}
      </div>
    </div>
  );
}
