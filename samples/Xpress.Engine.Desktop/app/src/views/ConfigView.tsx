import { useState } from 'react';
import { formatBytes, type AppSettings, type IndexDepthMode, type MemoryPreset, type MoveRemoval, type Snapshot } from '../api';
import { Confirm } from '../Confirm';
import { Dropdown } from '../Dropdown';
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
  { id: 'general', icon: 'gear', label: 'General', hint: 'Lo que vale para toda la app' },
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
  const [tab, setTab] = useState<Tab>(() => (localStorage.getItem('configTab') as Tab) || 'general');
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
        ? <div className="page wide"><p className="mute">Cargando la configuración…</p></div>
        : tab === 'general' ? <GeneralTab settings={settings} onSave={onSave} />
        : tab === 'structure' ? <StructureTab settings={settings} onSave={onSave} />
        : tab === 'write' ? <WriteTab settings={settings} onSave={onSave} />
        : tab === 'ram' ? <RamTab settings={settings} onSave={onSave} snapshot={snapshot} />
        : <IndexTab settings={settings} onSave={onSave} />}
    </div>
  );
}

function StructureTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  type Key = typeof structureCategories[number]['key'];
  const [key, setKey] = useState<Key>(() => {
    const saved = localStorage.getItem('structureCategory');
    return structureCategories.some(c => c.key === saved) ? saved as Key : structureCategories[0].key;
  });
  const choose = (k: Key) => { setKey(k); localStorage.setItem('structureCategory', k); };
  const c = structureCategories.find(x => x.key === key)!;
  return (
    <div className="page wide" role="tabpanel">
      <div className="ramhead">
        <h2>Estructura</h2>
        <div className="segmini" role="group" aria-label="Tipo de dispositivo">
          {structureCategories.map(x => (
            <button key={x.key} type="button" className={x.key === key ? 'chip on' : 'chip'}
              aria-pressed={x.key === key} onClick={() => choose(x.key)}>{x.label}</button>
          ))}
        </div>
      </div>
      <p className="mute">Dónde quedan los ficheros en {c.label.toLowerCase()}. Cada tipo de dispositivo tiene la suya.</p>
      <div className="devlist">
        <label className="dev">
          <Icon name={c.icon} size={16} />
          <div className="dinfo">
            <span>Al tirar en Destinos</span>
            <small>{structureOf(settings[c.key]).hint}</small>
          </div>
          <Dropdown label={`Estructura: ${c.label}`} value={settings[c.key]} onChange={v => onSave({ [c.key]: v })}
            options={structures.map(s => ({ value: s.mode, label: s.label, icon: s.icon }))} />
        </label>
        <label className="dev">
          <Icon name="search" size={16} />
          <div className="dinfo">
            <span>Al soltar en el explorador, usar esta estructura</span>
            <small>{settings[c.explorerKey] ? `Sí: «${structureOf(settings[c.key]).label}» dentro de la carpeta abierta` : 'No: como un explorador (un fichero queda suelto y una carpeta, con lo suyo)'}</small>
          </div>
          <button className="switch" role="switch" aria-checked={settings[c.explorerKey]} aria-label={`Usar la estructura en el explorador: ${c.label}`}
            onClick={e => { e.preventDefault(); onSave({ [c.explorerKey]: !settings[c.explorerKey] }); }} />
        </label>
      </div>
      <h2 className="sp">Carpeta personalizada</h2>
      <p className="mute">La misma para todos los dispositivos que usen «Carpeta personalizada».</p>
      <div className="devlist">
        <label className="dev">
          <Icon name="folderStar" size={16} />
          <div className="dinfo">
            <span>Nombre</span>
            <small>Hoy se usará: {settings.customFolderToday ?? settings.customFolder}</small>
          </div>
          <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} className="txtin" key={settings.customFolder} defaultValue={settings.customFolder}
            onBlur={e => e.target.value !== settings.customFolder && onSave({ customFolder: e.target.value })}
            onKeyDown={e => e.key === 'Enter' && (e.target as HTMLInputElement).blur()} aria-label="Nombre de la carpeta personalizada" />
        </label>
        <label className="dev">
          <Icon name="clock" size={16} />
          <div className="dinfo">
            <span>Añadir la fecha</span>
            <small>Queda como «{settings.customFolder} (dd-mm-aaaa)», con la fecha del día</small>
          </div>
          <button className="switch" role="switch" aria-checked={settings.addDateToCustomFolder} aria-label="Añadir la fecha"
            onClick={e => { e.preventDefault(); onSave({ addDateToCustomFolder: !settings.addDateToCustomFolder }); }} />
        </label>
      </div>
      <p className="mute note">«Solo ficheros» en una tirada: el botón del documento en la barra de arriba de Destinos, junto a la búsqueda, o Alt pulsada al soltar.</p>
    </div>
  );
}

function WriteTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page wide" role="tabpanel">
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

type RamRowDef = { key: RamKey; label: string; hint: string; values: number[]; unit: number; zeroLabel?: string };

const MB = 1024 * 1024;
const GB = 1024 * MB;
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
  { mode: 'bounded', label: 'Acotada', hint: 'Cola acotada por dispositivo: si el fichero cabe en la RAM libre (y «Limitar RAM» está apagado) se encola entero y el lector sigue; si no, la cola es la RAM por dispositivo + extra y espera al más lento de ese fichero' },
  { mode: 'throughput', label: 'Con adelantamiento', hint: 'La cola no tiene tope: los dispositivos rápidos se adelantan a los lentos, hasta el techo de toda la copia' },
];

/** Etiqueta corta del reparto. */
const memoryModeLabel = (mode: 'bounded' | 'throughput' | null | undefined) =>
  mode === 'throughput' ? 'Con adelantamiento' : 'Acotada';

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
      <Dropdown label={row.label} value={settings[row.key]} onChange={v => onSave({ [row.key]: v })}
        options={row.values.map(v => ({ value: v, label: v === 0 ? (row.zeroLabel ?? 'Nada') : formatBytes(v * row.unit) }))} />
    </label>
  );
}

function RamTab({ settings, onSave, snapshot }: {
  settings: AppSettings;
  onSave: (change: Partial<AppSettings>) => void;
  snapshot?: Snapshot;
}) {
  const memory = settings.memory;
  const advanced = settings.memoryPreset === 'advanced';
  const [pendingPreset, setPendingPreset] = useState<MemoryPreset>();
  const bounded = settings.memoryMode === 'bounded';
  const mode = memoryModes.find(m => m.mode === settings.memoryMode) ?? memoryModes[0];
  // El techo manual puede llegar a la RAM del equipo: nada de un tope fijo de 4 GB.
  const ramTotalGb = Math.max(0, Math.floor((snapshot?.systemRamTotal ?? 0) / GB));
  const autoGb = Math.max(0, Math.floor(((snapshot?.systemRamTotal ?? 0) - settings.freeRamGb * GB) / GB));
  const maxGb = ramTotalGb > 0 ? ramTotalGb : Math.max(16, Math.ceil(settings.sharedRamMb / 1024));
  const sharedValues = [0, ...Array.from({ length: maxGb }, (_, i) => (i + 1) * 1024)];
  if (settings.sharedRamMb > 0 && !sharedValues.includes(settings.sharedRamMb)) {
    sharedValues.push(settings.sharedRamMb);
    sharedValues.sort((a, b) => a - b);
  }
  const autoLabel = autoGb > 0 ? `Automático (${autoGb} GB)` : 'Automático';
  const sharedRow: RamRowDef = {
    key: 'sharedRamMb',
    label: 'Techo de RAM de toda la copia',
    hint: bounded
      ? 'Automático: toda la RAM del sistema menos la reserva. En acotado mandan los topes por dispositivo; el techo solo evita pasarse de la RAM del equipo'
      : 'Automático: toda la RAM del sistema menos la reserva. Un valor manual limita cuánto puede sumar toda la copia a la vez',
    values: sharedValues,
    unit: MB,
    zeroLabel: autoLabel,
  };

  // El engine fija el techo al arrancar: si el ajuste guardado ya no coincide, hay que reiniciar.
  const expectedCeiling = settings.sharedRamMb > 0
    ? settings.sharedRamMb * MB
    : Math.max(7 * MB, (snapshot?.systemRamTotal ?? 0) - settings.freeRamGb * GB);
  const ceilingPending = !!snapshot && Math.abs(expectedCeiling - snapshot.sharedRamCapacity) > MB;
  const restartPending = (memory?.restartRequired ?? false) || ceilingPending;

  const choices: { id: MemoryPreset; label: string }[] = memory?.presets ?? [
    { id: 'basic', label: 'Básico' },
    { id: 'balanced', label: 'Intermedio' },
    { id: 'advanced', label: 'Avanzado' },
  ];
  const preset = memory?.presets.find(p => p.id === settings.memoryPreset);
  const recommended = memory?.presets.find(p => p.id === memory?.recommended);

  // El nivel lo aplica el engine. Si venimos de Avanzado y hay valores propios, se avisa antes
  // de descartarlos; entre niveles el cambio es la propia elección del usuario.
  const choosePreset = (id: MemoryPreset) => {
    if (id === settings.memoryPreset) return;
    const target = memory?.presets.find(p => p.id === id);
    if (settings.memoryPreset === 'advanced' && target && target.sharedRamMb != null) {
      const differs = settings.memoryMode !== target.mode
        || settings.sharedRamMb !== target.sharedRamMb
        || settings.processRamMb !== target.processRamMb
        || settings.extraRamMb !== target.extraRamMb
        || settings.freeRamGb !== target.freeRamGb
        || settings.limitRam !== target.limitRam;
      if (differs) { setPendingPreset(id); return; }
    }
    onSave({ memoryPreset: id });
  };
  const pending = pendingPreset ? memory?.presets.find(p => p.id === pendingPreset) : undefined;

  const ceiling = preset?.sharedRamMb
    ? formatBytes(preset.sharedRamMb * MB)
    : settings.sharedRamMb === 0 ? autoLabel : formatBytes(settings.sharedRamMb * MB);
  const perDevice = preset?.processRamMb != null
    ? `${formatBytes(preset.processRamMb * MB)}${preset.extraRamMb ? ` + ${formatBytes(preset.extraRamMb * MB)} extra` : ', sin extra'}`
    : `${formatBytes(settings.processRamMb * MB)}${settings.extraRamMb > 0 ? ` + ${formatBytes(settings.extraRamMb * MB)} extra` : ', sin extra'}`;
  const reserve = preset?.freeRamGb != null ? formatBytes(preset.freeRamGb * GB) : formatBytes(settings.freeRamGb * GB);
  const trimmed = !!preset && preset.nominalSharedRamMb > 0
    && preset.sharedRamMb != null && preset.sharedRamMb < preset.nominalSharedRamMb;

  return (
    <div className="page wide" role="tabpanel">
      <div className="ramhead">
        <h2>Memoria</h2>
        <div className="segmini" role="group" aria-label="Nivel de ajustes de memoria">
          {choices.map(p => (
            <button key={p.id} type="button"
              className={settings.memoryPreset === p.id ? 'chip on' : 'chip'}
              aria-pressed={settings.memoryPreset === p.id}
              onClick={() => choosePreset(p.id)}>{p.label}</button>
          ))}
        </div>
      </div>
      {snapshot && (
        <p className="mute note">
          Ahora: {formatBytes(snapshot.sharedRamInUse)} en uso de {formatBytes(snapshot.sharedRamCapacity)}
          {settings.sharedRamMb === 0 && ' (automático)'}
          {snapshot.sharedRamRetained > 0 && <> · {formatBytes(snapshot.sharedRamRetained)} en búferes libres</>}
          {snapshot.process?.workingSet ? <> · proceso: {formatBytes(snapshot.process.workingSet)}</> : null}
        </p>
      )}
      {restartPending && snapshot && (
        <p className="mute note">El techo guardado cambia al reiniciar: ahora sigue en {formatBytes(snapshot.sharedRamCapacity)}.</p>
      )}
      {recommended && memory && recommended.id !== settings.memoryPreset && (
        <p className="mute note">
          Este equipo tiene {formatBytes(memory.systemRamTotal)} de RAM: se recomienda <b>{recommended.label}</b>
          {recommended.targetPcRamGb > 0 ? ` (para PCs de ~${recommended.targetPcRamGb} GB)` : ''}.
        </p>
      )}

      {advanced ? (
        <>
          <h2 className="sp">Reparto</h2>
          <div className="devlist">
            <label className="dev">
              <Icon name="stack" size={16} />
              <div className="dinfo">
                <span>Modo</span>
                <small>{mode.hint}</small>
              </div>
              <Dropdown label="Reparto de la memoria" value={settings.memoryMode} onChange={v => onSave({ memoryMode: v })}
                options={memoryModes.map(m => ({ value: m.mode, label: m.label }))} />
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
            <RamRow row={sharedRow} settings={settings} onSave={onSave} />
            <RamRow row={freeRamRow} settings={settings} onSave={onSave} />
          </div>
          <p className="mute note">El techo total se aplica al reiniciar; los topes por dispositivo, al momento. Al volver a un nivel se aplican sus valores.</p>
        </>
      ) : (
        <>
          <h2 className="sp">{preset ? `${preset.label} · valores del nivel` : 'Valores del nivel'}</h2>
          <div className="presetbox">
            <span>Pensado para</span><b>{preset?.targetPcRamGb ? `PCs de ~${preset.targetPcRamGb} GB` : '—'}</b>
            <span>Modo</span><b>{memoryModeLabel(preset?.mode ?? settings.memoryMode)}</b>
            <span>Techo</span><b>{ceiling}</b>
            <span>Por dispositivo</span><b>{perDevice}</b>
            <span>Reserva del sistema</span><b>{reserve}</b>
            <span>Limitar RAM</span><b>{(preset?.limitRam ?? settings.limitRam) ? 'Sí' : 'No'}</b>
          </div>
          {trimmed && <p className="mute note">El techo se recortó a la RAM de este equipo: {ceiling}.</p>}
          <p className="mute note">Este nivel lo aplica el engine. Para cambiar el modo o cualquier tope, pasa a Avanzado.</p>
        </>
      )}

      {pending && pendingPreset && (
        <Confirm
          text={`Se aplica ${pending.label}`}
          detail="Se descartan los ajustes actuales de memoria y se usan los valores del nivel."
          yes="Aplicar"
          onYes={() => { const id = pendingPreset; setPendingPreset(undefined); onSave({ memoryPreset: id }); }}
          onNo={() => setPendingPreset(undefined)}
        />
      )}
    </div>
  );
}

type IndexKey = 'indexDisk' | 'indexMemory' | 'indexCell';

const indexRows: { key: IndexKey; icon: IconName; label: string }[] = [
  { key: 'indexDisk', icon: 'disk', label: 'Discos y red' },
  { key: 'indexMemory', icon: 'usb', label: 'Memorias' },
  { key: 'indexCell', icon: 'phone', label: 'Celulares y tablets' },
];

const indexModes: { mode: IndexDepthMode; label: string; hint: string }[] = [
  { mode: 'off', label: 'No', hint: 'Cada visita lee el dispositivo' },
  { mode: 'root', label: 'Solo la raíz', hint: 'Solo la carpeta que abres; lo de dentro se lee al entrar' },
  { mode: 'two', label: 'Dos niveles', hint: 'La carpeta que abres y un nivel más' },
  { mode: 'full', label: 'Todo el dispositivo', hint: 'Se recorre de fondo, poco a poco; solo se elige a mano' },
];

function IndexTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  return (
    <div className="page wide" role="tabpanel">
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
              <Dropdown label={`Indexado: ${r.label}`} value={settings[r.key]} onChange={v => onSave({ [r.key]: v })}
                options={indexModes.map(m => ({ value: m.mode, label: m.label }))} />
            </label>
          );
        })}
      </div>
      <p className="mute note">«Todo» recorre el dispositivo entero de fondo; en un disco grande tarda y gasta batería. Lo normal es la raíz o dos niveles.</p>
    </div>
  );
}

const moveRemovals: { value: MoveRemoval; label: string; hint: string }[] = [
  { value: 'recycle', label: 'A la papelera', hint: 'El origen se puede recuperar de la papelera' },
  { value: 'delete', label: 'Borrar', hint: 'El origen se borra directamente, sin pasar por la papelera' },
];

function GeneralTab({ settings, onSave }: { settings: AppSettings; onSave: (change: Partial<AppSettings>) => void }) {
  const removal = moveRemovals.find(m => m.value === settings.moveRemoval) ?? moveRemovals[0];
  return (
    <div className="page wide" role="tabpanel">
      <h2>General</h2>
      <div className="devlist">
        <label className="dev">
          <Icon name="modeMove" size={16} />
          <div className="dinfo">
            <span>Al mover, el origen</span>
            <small>{removal.hint}</small>
          </div>
          <Dropdown label="Al mover, el origen" value={removal.value} onChange={v => onSave({ moveRemoval: v as MoveRemoval })}
            options={moveRemovals.map(m => ({ value: m.value, label: m.label }))} />
        </label>
      </div>
    </div>
  );
}
