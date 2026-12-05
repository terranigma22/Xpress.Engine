import { useState } from 'react';
import { formatBytes, type AppSettings, type IndexDepthMode, type StructureMode } from '../api';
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
  { id: 'index', icon: 'search', label: 'Indexado', hint: 'Cuánto recuerda el explorador de cada dispositivo' },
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
        : tab === 'ram' ? <RamTab settings={settings} onSave={onSave} />
        : <IndexTab settings={settings} onSave={onSave} />}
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
          <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} className="txtin" key={settings.customFolder} defaultValue={settings.customFolder}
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

type NumberKey = 'processRamMb' | 'extraRamMb' | 'freeRamGb';

const MB = 1024 * 1024;
const ramRows: { key: NumberKey; label: string; hint: string; values: number[]; unit: number }[] = [
  { key: 'freeRamGb', label: 'RAM libre que se deja al sistema', hint: 'La copia nunca la ocupa: si la RAM libre baja de aquí, la lectura espera',
    values: Array.from({ length: 9 }, (_, i) => i), unit: 1024 * MB },
  { key: 'processRamMb', label: 'RAM por dispositivo', hint: 'Lo que cada dispositivo puede tener leído sin escribir para aceptar otro fichero',
    values: Array.from({ length: 16 }, (_, i) => (i + 1) * 256), unit: MB },
  { key: 'extraRamMb', label: 'RAM extra por dispositivo', hint: 'Para aceptar ficheros: un dispositivo algo por encima de su RAM se suma a la lectura de los demás en vez de esperar otra',
    values: Array.from({ length: 9 }, (_, i) => i * 128), unit: MB },
];

function RamTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page" role="tabpanel">
      <h2>Memoria</h2>
      <p className="mute">Cómo reparte la RAM el lector entre los dispositivos que copian lo mismo. Se aplica al momento, también en plena copia.</p>
      <div className="devlist">
        {ramRows.map(r => (
          <label className="dev" key={r.key}>
            <Icon name="stack" size={16} />
            <div className="dinfo">
              <span>{r.label}</span>
              <small>{r.hint}</small>
            </div>
            <select value={settings[r.key]} onChange={e => onSave({ [r.key]: Number(e.target.value) })} aria-label={r.label}>
              {r.values.map(v => <option key={v} value={v}>{v === 0 ? 'Nada' : formatBytes(v * r.unit)}</option>)}
            </select>
          </label>
        ))}
        <label className="dev">
          <Icon name="stack" size={16} />
          <div className="dinfo">
            <span>Limitar uso de la RAM por dispositivo</span>
            <small>Ningún dispositivo pasa de su RAM más la extra, ni a mitad de un fichero: el lector lo espera. Usa menos memoria, pero un dispositivo lento frena más a los rápidos</small>
          </div>
          <button className="switch" role="switch" aria-checked={settings.limitRam} aria-label="Limitar uso de la RAM"
            onClick={e => { e.preventDefault(); onSave({ limitRam: !settings.limitRam }); }} />
        </label>
      </div>
    </div>
  );
}

type IndexKey = 'indexDisk' | 'indexMemory' | 'indexCell';

const indexRows: { key: IndexKey; icon: IconName; label: string }[] = [
  { key: 'indexDisk', icon: 'disk', label: 'Discos y red' },
  { key: 'indexMemory', icon: 'usb', label: 'Memorias' },
  { key: 'indexCell', icon: 'phone', label: 'Celulares' },
];

const indexModes: { mode: IndexDepthMode; label: string; hint: string }[] = [
  { mode: 'off', label: 'No', hint: 'Cada visita lee el dispositivo' },
  { mode: 'root', label: 'Solo la raíz', hint: 'El primer nivel visible; lo de dentro se lee al entrar' },
  { mode: 'two', label: 'Dos niveles', hint: 'La raíz y un nivel más de carpetas' },
  { mode: 'full', label: 'Todo el dispositivo', hint: 'Se recorre de fondo, poco a poco; solo se elige a mano' },
];

function IndexTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page" role="tabpanel">
      <h2>Indexado</h2>
      <p className="mute">Cuánto recuerda el explorador de cada dispositivo. Se recuerda lo que visitas y, por adelantado, solo hasta la profundidad de aquí: por defecto la raíz, el primer nivel visible. El índice va de fondo y nunca quita velocidad a la copia. En Dispositivos se puede ajustar uno a uno.</p>
      <div className="devlist">
        {indexRows.map(r => {
          const mode = indexModes.find(m => m.mode === settings[r.key]) ?? indexModes[1];
          return (
            <label className="dev" key={r.key}>
              <Icon name={r.icon} size={16} />
              <div className="dinfo">
                <span>{r.label}</span>
                <small>{mode.hint}</small>
              </div>
              <select value={settings[r.key]} onChange={e => onSave({ [r.key]: e.target.value as IndexDepthMode })} aria-label={`Indexado: ${r.label}`}>
                {indexModes.map(m => <option key={m.mode} value={m.mode}>{m.label}</option>)}
              </select>
            </label>
          );
        })}
      </div>
      <p className="mute note">«Todo» recorre el dispositivo entero de fondo; en un disco grande tarda y gasta batería. Lo normal es la raíz o dos niveles.</p>
    </div>
  );
}
