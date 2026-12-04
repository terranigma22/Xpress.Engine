import { Fragment, useEffect, useMemo, useState } from 'react';
import { api, ApiError, formatBytes, formatTime, formatSpeed, type DayDevice, type DayView, type DeviceKind } from '../api';
import { Icon, type IconName } from '../icons';
import { kindIcon, kindName } from '../model';

const time = (iso: string) => formatTime(iso);
const fileName = (path: string) => path.split(/[\\/]/).pop() ?? path;
const folderOf = (path: string) => path.split(/[\\/]/).slice(0, -1).join('/');

/** Cada cosa en su pestaña: lo copiado a los dispositivos y lo borrado de ellos. */
type Tab = 'copied' | 'deleted';
type DayFile = DayDevice['items'][number];
/** Hecho fuera de la app (copiado o borrado desde el Finder, el teléfono…): lleva un punto delante. */
const outsideApp = (f: DayFile) => !f.failed && !!f.reason;

type SortKey = 'time' | 'name' | 'files' | 'size' | 'speed';
interface Sort { key: SortKey; desc: boolean }
const sortKeys: SortKey[] = ['time', 'name', 'files', 'size', 'speed'];
function savedSort(): Sort {
  try {
    const s = JSON.parse(localStorage.getItem('todaySort') ?? '') as Sort;
    if (sortKeys.includes(s.key)) return { key: s.key, desc: !!s.desc };
  } catch { /* sin guardar: el orden de siempre */ }
  return { key: 'time', desc: true };
}

/** Lo de un dispositivo en una pestaña: sus ficheros y los números de su fila. */
function viewOf(d: DayDevice, tab: Tab) {
  const items = d.items.filter(f => (tab === 'deleted') === f.deleted);
  return tab === 'copied'
    ? { items, files: d.files, bytes: d.bytes, speed: d.speed, at: d.end }
    : { items, files: d.deleted, bytes: d.deletedBytes, speed: 0, at: items.length > 0 ? items[items.length - 1].at : d.end };
}

function sortDevices(list: DayDevice[], tab: Tab, { key, desc }: Sort) {
  const by = (d: DayDevice): number | string => {
    const v = viewOf(d, tab);
    return key === 'time' ? v.at : key === 'name' ? d.name : key === 'files' ? v.files : key === 'size' ? v.bytes : v.speed;
  };
  return [...list].sort((a, b) => {
    const x = by(a), y = by(b);
    const c = typeof x === 'string' ? x.localeCompare(y as string, 'es', { numeric: true, sensitivity: 'base' }) : x - (y as number);
    return (desc ? -c : c) || b.end.localeCompare(a.end);
  });
}

/**
 * Lo de hoy, con la misma forma que «Destinos», en dos pestañas: «Copiado» (lo que se llevó cada
 * dispositivo) y «Borrados» (lo que desapareció de cada uno, desde la app o fuera de ella). Una
 * tabla con un dispositivo por línea; al pulsar una se ven sus ficheros debajo. Lo anota el engine
 * fichero a fichero, así que sigue ahí tras un cierre o un apagón.
 */
export function TodayView() {
  const [day, setDay] = useState<DayView | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [query, setQuery] = useState('');
  const [searching, setSearching] = useState(false);
  const [open, setOpen] = useState<string | null>(null);
  const [tab, setTab] = useState<Tab>('copied');
  const [exporting, setExporting] = useState(false);
  const [exportError, setExportError] = useState<string | null>(null);
  const [sort, setSort] = useState<Sort>(savedSort);
  useEffect(() => localStorage.setItem('todaySort', JSON.stringify(sort)), [sort]);
  const sortBy = (key: SortKey) => setSort(s => ({ key, desc: s.key === key ? !s.desc : key !== 'name' }));

  useEffect(() => {
    let alive = true;
    const load = () => api.today()
      .then(d => { if (alive) { setDay(d); setError(null); } })
      .catch((e: unknown) => {
        if (!alive) return;
        // 404: el engine en marcha es de antes de esta página (se arregla al reiniciar la app).
        setError(e instanceof ApiError && e.status === 404
          ? 'El engine en marcha no lleva historial: reinicia la app.'
          : `No se pudo leer lo de hoy: ${e instanceof Error ? e.message : String(e)}`);
      });
    load();
    const timer = setInterval(load, 5000);
    return () => { alive = false; clearInterval(timer); };
  }, []);

  const q = query.trim().toLowerCase();
  const inTab = useMemo(() => (day?.devices ?? []).filter(d => viewOf(d, tab).items.length > 0), [day, tab]);
  const devices = useMemo(() => inTab.filter(d => !q
    || d.name.toLowerCase().includes(q) || viewOf(d, tab).items.some(f => f.path.toLowerCase().includes(q))), [inTab, q, tab]);
  const sorted = useMemo(() => sortDevices(devices, tab, sort), [devices, tab, sort]);
  const t = day?.totals;
  const copiedDevices = (day?.devices ?? []).filter(d => viewOf(d, 'copied').items.length > 0).length;
  const deletedDevices = (day?.devices ?? []).filter(d => d.deleted > 0).length;
  const sum = (pick: (f: DayFile) => boolean) => (day?.devices ?? []).flatMap(d => d.items).filter(pick)
    .reduce((a, f) => ({ count: a.count + 1, bytes: a.bytes + f.size }), { count: 0, bytes: 0 });
  const outCopied = sum(f => !f.deleted && outsideApp(f));
  const outDeleted = sum(f => f.deleted && outsideApp(f));
  const columns = [['time', 'Hora', ''], ['name', 'Dispositivo', ''], ['files', tab === 'copied' ? 'Ficheros' : 'Borrados', 'r'],
    ['size', 'Tamaño', 'r'], ...(tab === 'copied' ? [['speed', 'Media', 'r'] as const] : [])] as const;
  const pick = (next: Tab) => { setTab(next); setOpen(null); };

  return (
    <div className="today-page">
      <div className="tabs" role="tablist" aria-label="Qué ver">
        <button role="tab" aria-selected={tab === 'copied'} onClick={() => pick('copied')}>
          <Icon name="copying" size={14} />Copiado <b>{t?.files ?? 0}</b>
        </button>
        <button role="tab" aria-selected={tab === 'deleted'} onClick={() => pick('deleted')}>
          <Icon name="trash" size={14} />Borrados <b className={t && t.deleted > 0 ? 'bad' : undefined}>{t?.deleted ?? 0}</b>
        </button>
        <span className="grow" />
        {searching || query
          ? <div className="search open"><Icon name="search" size={13} />
              <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} autoFocus placeholder="Buscar" value={query} onChange={e => setQuery(e.target.value)}
                onBlur={() => setSearching(false)} onKeyDown={e => e.key === 'Escape' && (setQuery(''), setSearching(false))}
                aria-label="Buscar dispositivo o fichero" />
              {query && <button className="clear" aria-label="Borrar la búsqueda" data-tip="Borrar la búsqueda" onMouseDown={e => e.preventDefault()}
                onClick={() => { setQuery(''); setSearching(false); }}><Icon name="x" size={13} /></button>}</div>
          : <button className="ib" data-tip="Buscar" aria-label="Buscar" onClick={() => setSearching(true)}><Icon name="search" size={15} /></button>}
        {exportError && <span className="chip bad exporterr" role="alert">{exportError}</span>}
        <button className="dbtn export" aria-label="Exportar el día" data-tip={`Exportar: guarda el día (lo copiado y lo borrado)\nen un HTML en Descargas`} data-tip-end=""
          disabled={exporting || !day} onClick={() => {
            setExporting(true); setExportError(null);
            api.exportToday()
              .catch((e: unknown) => setExportError(`No se pudo exportar: ${e instanceof Error ? e.message : String(e)}`))
              .finally(() => setExporting(false));
          }}><Icon name="download" size={16} /></button>
      </div>
      <Stats cards={tab === 'copied' ? [
        { icon: 'copying', label: 'Copiado', value: formatBytes(t?.bytes ?? 0), sub: `${t?.files ?? 0} fichero${t?.files === 1 ? '' : 's'}`, tone: 'main' },
        { icon: 'devices', label: 'Dispositivos', value: String(copiedDevices), sub: 'atendidos' },
        { label: 'Fuera de la app', value: String(outCopied.count), sub: formatBytes(outCopied.bytes), tone: outCopied.count > 0 ? 'ok' : undefined, dot: 'ok' },
        { icon: 'alert', label: 'Con error', value: String(t?.errors ?? 0), sub: 'sin copiar', tone: t && t.errors > 0 ? 'bad' : undefined },
      ] : [
        { icon: 'trash', label: 'Borrado', value: formatBytes(t?.deletedBytes ?? 0), sub: `${t?.deleted ?? 0} fichero${t?.deleted === 1 ? '' : 's'}`, tone: 'bad' },
        { icon: 'devices', label: 'Dispositivos', value: String(deletedDevices), sub: 'con algo borrado' },
        { label: 'Fuera de la app', value: String(outDeleted.count), sub: formatBytes(outDeleted.bytes), tone: outDeleted.count > 0 ? 'bad' : undefined, dot: 'bad' },
        { icon: 'files', label: 'Desde la app', value: String((t?.deleted ?? 0) - outDeleted.count), sub: formatBytes((t?.deletedBytes ?? 0) - outDeleted.bytes) },
      ]} />

      <main className="list">
        {devices.length > 0 && (
          <table className="clist today" aria-label={tab === 'copied' ? 'Copiado hoy' : 'Borrado hoy'}>
            <colgroup><col className="c-time" /><col /><col className="c-files" /><col className="c-size" />{tab === 'copied' && <col className="c-speed" />}</colgroup>
            <thead><tr>
              {columns.map(([key, label, cls]) => (
                <th key={key} className={cls} aria-sort={sort.key === key ? (sort.desc ? 'descending' : 'ascending') : 'none'}>
                  <button className={`sorth${sort.key === key ? ' on' : ''}`} onClick={() => sortBy(key)} data-tip={`Ordenar por ${label.toLowerCase()}`}>
                    {label}{sort.key === key && <Icon name={sort.desc ? 'down' : 'up'} size={11} />}
                  </button>
                </th>
              ))}
            </tr></thead>
            <tbody>
              {sorted.map(d => (
                <Device key={d.session} d={d} tab={tab} open={open === d.session || (q.length > 0 && !d.name.toLowerCase().includes(q))} query={q}
                  onToggle={() => setOpen(open === d.session ? null : d.session)} />
              ))}
            </tbody>
          </table>
        )}
        {!day && <div className="blank">{error ? <b className="bad">{error}</b> : <span>Cargando…</span>}</div>}
        {day && inTab.length === 0 && (tab === 'copied'
          ? <div className="blank"><Icon name="history" size={22} />
              <b>Todavía no se ha copiado nada hoy</b>
              <span>Cada dispositivo atendido aparece aquí con lo que se llevó.</span>
            </div>
          : <div className="blank"><Icon name="trash" size={22} />
              <b>Hoy no se ha borrado nada</b>
              <span>Aquí aparece cada fichero que desaparezca de un dispositivo conectado, desde la app o fuera de ella.</span>
            </div>)}
        {day && inTab.length > 0 && devices.length === 0 && <div className="blank"><b>Nada coincide con «{query}»</b></div>}
      </main>
    </div>
  );
}

function Device({ d, tab, open, query, onToggle }: { d: DayDevice; tab: Tab; open: boolean; query: string; onToggle: () => void }) {
  const v = viewOf(d, tab);
  const items = query && !d.name.toLowerCase().includes(query) ? v.items.filter(f => f.path.toLowerCase().includes(query)) : v.items;
  const kind = d.kind ? kindName(d.kind as DeviceKind) : '';
  const outside = v.items.filter(outsideApp).length;
  return (
    <Fragment>
      <tr className={`tday${open ? ' open' : ''}`} onClick={onToggle} aria-expanded={open}>
        <td className="mute">{time(v.at)}</td>
        <td>
          <div className="cname">
            <Icon name={open ? 'chevronDown' : 'chevron'} size={12} />
            <Icon name={d.kind ? kindIcon(d.kind as DeviceKind) : 'disk'} size={14} />
            <span className="name" data-tip={`${kind}${kind ? ' · ' : ''}${time(d.start)} → ${time(d.end)} · ${d.root}`}>{d.name}</span>
            {tab === 'copied' && d.errors > 0 && <span className="now bad">{d.errors} con error</span>}
            {outside > 0 && <span className={`now ${tab === 'deleted' ? 'bad' : 'mute'}`} data-tip={`${outside} ${tab === 'copied' ? 'copiados' : 'borrados'} fuera de la app`}><i className={`who${tab === 'copied' ? ' ok' : ''}`} />{outside}</span>}
          </div>
        </td>
        <td className={`r${tab === 'deleted' ? ' bad' : ''}`}>{v.files}</td>
        <td className={`r${tab === 'deleted' ? ' bad' : ''}`}>{formatBytes(v.bytes)}</td>
        {tab === 'copied' && <td className="r mute">{v.speed > 0 ? formatSpeed(v.speed) : '—'}</td>}
      </tr>
      {open && items.map((f, i) => tab === 'copied' ? <CopiedFile key={i} f={f} /> : <DeletedFile key={i} f={f} />)}
    </Fragment>
  );
}

function CopiedFile({ f }: { f: DayFile }) {
  return (
    <tr className={`tfile${f.failed ? ' bad' : ''}`}>
      <td className="mute">{time(f.at)}</td>
      <td><span className="fname" data-tip={outsideApp(f) ? `${f.path}\nCopiado fuera de la app` : f.reason ?? f.path}>
        {outsideApp(f) && <i className="who ok" aria-label="Fuera de la app" />}{fileName(f.path)}</span>
        {f.failed ? <span className="now bad"> error</span> : null}</td>
      <td />
      <td className="r mute">{formatBytes(f.size)}</td>
      <td />
    </tr>
  );
}

/** Un fichero borrado: el nombre a la vista, con un punto delante si se borró fuera de la app; la carpeta, al pasar el ratón. */
function DeletedFile({ f }: { f: DayFile }) {
  const folder = folderOf(f.path);
  return (
    <tr className="tfile bad">
      <td className="mute">{time(f.at)}</td>
      <td><span className="fname" data-tip={`${folder ? `${folder}\n` : ''}${f.reason ? 'Borrado fuera de la app' : 'Borrado desde la app'}`}>
        {outsideApp(f) && <i className="who" aria-label="Fuera de la app" />}{fileName(f.path)}</span></td>
      <td />
      <td className="r bad">{formatBytes(f.size)}</td>
    </tr>
  );
}

interface Card { icon?: IconName; label: string; value: string; sub?: string; tone?: 'main' | 'ok' | 'bad'; dot?: 'ok' | 'bad' }

/** Los números del día en una sola tarjeta: cada dato con su icono, separados por una raya fina. */
function Stats({ cards }: { cards: Card[] }) {
  return (
    <section className="stats" aria-label="Resumen">
      <div className="statcard">
        {cards.map(c => (
          <div key={c.label} className={`stat${c.tone ? ` ${c.tone}` : ''}`}>
            <span className="sico">{c.dot ? <i className={`who${c.dot === 'ok' ? ' ok' : ''}`} /> : c.icon && <Icon name={c.icon} size={16} />}</span>
            <div><b>{c.value}</b><span>{c.label}{c.sub ? ` · ${c.sub}` : ''}</span></div>
          </div>
        ))}
      </div>
    </section>
  );
}
