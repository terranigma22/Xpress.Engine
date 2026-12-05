import { useState } from 'react';
import { formatBytes, type AppSettings, type IndexDepthMode, type Snapshot, type StructureMode } from '../api';
import { Icon, type IconName } from '../icons';
import { structureCategories, structureOf, structures } from '../model';

type BoolKey = 'unbufferedInternal' | 'unbufferedNetwork' | 'unbufferedExternal' | 'unbufferedMemory';

const writeRows: { key: BoolKey; icon: IconName; label: string }[] = [
  { key: 'unbufferedInternal', icon: 'hdd', label: 'Discos internos y de arranque' },
  { key: 'unbufferedNetwork', icon: 'net', label: 'Discos de red' },
  { key: 'unbufferedExternal', icon: 'disk', label: 'Discos externos' },
  { key: 'unbufferedMemory', icon: 'usb', label: 'Memorias y celulares' },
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
export function ConfigView({ settings, onSave, snapshot }: {
  settings?: AppSettings;
  onSave: (change: Partial<AppSettings>) => void;
  snapshot?: Snapshot;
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
        : tab === 'ram' ? <RamTab settings={settings} onSave={onSave} snapshot={snapshot} />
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
      <h2>Escritura</h2>
      <p className="mute">Con o sin la caché del sistema, por tipo de dispositivo. <b>Marcado: sin búfer · desmarcado: con búfer.</b> Se aplica a los dispositivos que se conecten después de cambiarlo.</p>
      <div className="devlist">
        {writeRows.map(r => (
          <label className="dev" key={r.key}>
            <Icon name={r.icon} size={16} />
            <div className="dinfo">
              <span>{r.label}</span>
            </div>
            <span className={settings[r.key] ? 'bufstate on' : 'bufstate'}>{settings[r.key] ? 'Sin búfer' : 'Con búfer'}</span>
            <button className="switch" role="switch" aria-checked={settings[r.key]} aria-label={`${r.label}: ${settings[r.key] ? 'sin búfer' : 'con búfer'}`}
              onClick={e => { e.preventDefault(); onSave({ [r.key]: !settings[r.key] }); }} />
          </label>
        ))}
      </div>
    </div>
  );
}

type RamKey = 'sharedRamMb' | 'processRamMb' | 'extraRamMb' | 'freeRamGb';

type RamRowDef = { key: RamKey; label: string; hint: string; values: number[]; unit: number };

const MB = 1024 * 1024;
const mb256 = Array.from({ length: 16 }, (_, i) => (i + 1) * 256);

// La RAM de cada dispositivo: lo que de verdad se toca en el día a día.
const deviceRamRows: RamRowDef[] = [
  { key: 'processRamMb', label: 'RAM por dispositivo', hint: 'Lo que cada dispositivo puede tener leído sin escribir para aceptar otro fichero',
    values: mb256, unit: MB },
  { key: 'extraRamMb', label: 'RAM extra por dispositivo', hint: 'Para aceptar ficheros: un dispositivo algo por encima de su RAM se suma a la lectura de los demás en vez de esperar otra',
    values: Array.from({ length: 9 }, (_, i) => i * 128), unit: MB },
];

// Lo que protege a todo el proceso por encima de los dispositivos.
const freeRamRow: RamRowDef = {
  key: 'freeRamGb', label: 'RAM libre que se deja al sistema',
  hint: 'La copia nunca la ocupa: si la RAM libre baja de aquí, la lectura espera',
  values: Array.from({ length: 9 }, (_, i) => i), unit: 1024 * MB,
};

type MemoryMode = 'bounded' | 'throughput';

const memoryModes: { mode: MemoryMode; label: string; hint: string }[] = [
  { mode: 'bounded', label: 'Acotada (como el Copier)', hint: 'Cada dispositivo tiene una cola acotada por fichero y el lector espera al más lento: manda la RAM de cada dispositivo y la memoria es predecible' },
  { mode: 'throughput', label: 'Con adelantamiento', hint: 'La cola no tiene tope: los dispositivos rápidos se adelantan a los lentos, hasta el techo de toda la copia' },
];

function RamRow({ row, settings, onSave }: {
  row: RamRowDef;
  settings: AppSettings;
  onSave: (change: Partial<AppSettings>) => void;
}) {
  return (
    <label className="dev">
      <Icon name="stack" size={16} />
      <div className="dinfo">
        <span>{row.label}</span>
        <small>{row.hint}</small>
      </div>
      <select value={settings[row.key]} onChange={e => onSave({ [row.key]: Number(e.target.value) })} aria-label={row.label}>
        {row.values.map(v => <option key={v} value={v}>{v === 0 ? 'Nada' : formatBytes(v * row.unit)}</option>)}
      </select>
    </label>
  );
}

function RamTab({ settings, onSave, snapshot }: {
  settings: AppSettings;
  onSave: (change: Partial<AppSettings>) => void;
  snapshot?: Snapshot;
}) {
  const bounded = settings.memoryMode === 'bounded';
  const mode = memoryModes.find(m => m.mode === settings.memoryMode) ?? memoryModes[0];
  const sharedRow: RamRowDef = {
    key: 'sharedRamMb',
    label: 'Techo de RAM de toda la copia',
    hint: bounded
      ? 'Techo de seguridad: en acotado manda la RAM de cada dispositivo; solo se alcanza con varios destinos a la vez o con un fichero enorme que quepa en la RAM libre'
      : 'Límite principal en este modo: lo que suman todos los dispositivos a la vez',
    values: mb256,
    unit: MB,
  };

  return (
    <div className="page" role="tabpanel">
      <h2>Memoria</h2>
      <p className="mute">El modo decide qué frena al lector. En acotada manda la RAM de cada dispositivo; en adelantamiento, el techo de toda la copia. Los topes por dispositivo se aplican al momento; el techo total, al reiniciar.</p>
      {snapshot && (
        <p className="mute note">
          Ahora: {formatBytes(snapshot.sharedRamInUse)} en uso de {formatBytes(snapshot.sharedRamCapacity)}
          {snapshot.sharedRamRetained > 0 && <> · {formatBytes(snapshot.sharedRamRetained)} en búferes libres</>}
          {snapshot.process?.workingSet ? <> · proceso: {formatBytes(snapshot.process.workingSet)}</> : null}
        </p>
      )}

      <h2 className="sp">Reparto</h2>
      <div className="devlist">
        <label className="dev">
          <Icon name="stack" size={16} />
          <div className="dinfo">
            <span>Modo</span>
            <small>{mode.hint}</small>
          </div>
          <select value={settings.memoryMode} onChange={e => onSave({ memoryMode: e.target.value as MemoryMode })} aria-label="Reparto de la memoria">
            {memoryModes.map(m => <option key={m.mode} value={m.mode}>{m.label}</option>)}
          </select>
        </label>
      </div>

      <h2 className="sp">Por dispositivo</h2>
      <div className="devlist">
        {deviceRamRows.map(row => <RamRow key={row.key} row={row} settings={settings} onSave={onSave} />)}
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

      <h2 className="sp">Toda la copia</h2>
      <div className="devlist">
        {bounded ? (
          <details className="adv">
            <summary>Avanzado: techo de RAM de toda la copia ({formatBytes(settings.sharedRamMb * MB)})</summary>
            <p className="mute note">{sharedRow.hint}. Se aplica al reiniciar.</p>
            <div className="devlist">
              <RamRow row={sharedRow} settings={settings} onSave={onSave} />
            </div>
          </details>
        ) : (
          <RamRow row={sharedRow} settings={settings} onSave={onSave} />
        )}
        <RamRow row={freeRamRow} settings={settings} onSave={onSave} />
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
  { mode: 'root', label: 'Solo la raíz', hint: 'Solo la carpeta que abres; lo de dentro se lee al entrar' },
  { mode: 'two', label: 'Dos niveles', hint: 'La carpeta que abres y un nivel más' },
  { mode: 'full', label: 'Todo el dispositivo', hint: 'Se recorre de fondo, poco a poco; solo se elige a mano' },
];

function IndexTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page" role="tabpanel">
      <h2>Indexado</h2>
      <p className="mute">Cuánto recuerda el explorador de cada dispositivo. La profundidad se cuenta desde la carpeta que abres: «Dos niveles» guarda esa carpeta y un nivel más, estés donde estés. El índice va de fondo y nunca quita velocidad a la copia. En Dispositivos se puede ajustar uno a uno.</p>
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
