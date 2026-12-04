import { Fragment, useEffect, useMemo, useState } from 'react';
import { api, ApiError, formatBytes, formatSpeed, type DayDevice, type DayView, type DeviceKind } from '../api';
import { Icon } from '../icons';
import { kindIcon, kindName } from '../model';

const time = (iso: string) => new Date(iso).toLocaleTimeString('es-ES', { hour: '2-digit', minute: '2-digit', hour12: false });
const fileName = (path: string) => path.split(/[\\/]/).pop() ?? path;

/**
 * Lo copiado hoy, con la misma forma que «Destinos»: la barra con los totales y una tabla con un
 * dispositivo por línea; al pulsar una se ven sus ficheros debajo. Lo anota el engine fichero a
 * fichero, así que sigue ahí tras un cierre o un apagón.
 */
export function TodayView() {
  const [day, setDay] = useState<DayView | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [query, setQuery] = useState('');
  const [searching, setSearching] = useState(false);
  const [open, setOpen] = useState<string | null>(null);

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
  const devices = useMemo(() => (day?.devices ?? []).filter(d => !q
    || d.name.toLowerCase().includes(q) || d.items.some(f => f.path.toLowerCase().includes(q))), [day, q]);
  const t = day?.totals;

  return (
    <>
      <header className="counters">
        <span className="chip total" data-tip="Copiado hoy"><b>{formatBytes(t?.bytes ?? 0)}</b></span>
        <span className="chip" data-tip="Dispositivos"><b>{t?.devices ?? 0}</b> D</span>
        <span className="chip" data-tip="Ficheros"><b>{t?.files ?? 0}</b> F</span>
        {t && t.errors > 0 && <span className="chip bad" data-tip="Ficheros que fallaron y no se copiaron después"><b className="bad">{t.errors}</b> con error</span>}
        {/* Abierta, la búsqueda ocupa todo el hueco hasta los contadores. */}
        {!(searching || query) && <span className="grow" />}
        {searching || query
          ? <div className="search open"><Icon name="search" size={13} />
              <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} autoFocus placeholder="Buscar" value={query} onChange={e => setQuery(e.target.value)}
                onBlur={() => setSearching(false)} onKeyDown={e => e.key === 'Escape' && (setQuery(''), setSearching(false))}
                aria-label="Buscar dispositivo o fichero" /></div>
          : <button className="ib" data-tip="Buscar" aria-label="Buscar" onClick={() => setSearching(true)}><Icon name="search" size={15} /></button>}
      </header>

      <main className="list">
        {devices.length > 0 && (
          <table className="clist today" aria-label="Copiado hoy">
            <colgroup><col className="c-time" /><col /><col className="c-files" /><col className="c-size" /><col className="c-speed" /></colgroup>
            <thead><tr><th>Hora</th><th>Dispositivo</th><th className="r">Ficheros</th><th className="r">Tamaño</th><th className="r">Media</th></tr></thead>
            <tbody>
              {devices.map(d => (
                <Device key={d.session} d={d} open={open === d.session || (q.length > 0 && !d.name.toLowerCase().includes(q))} query={q}
                  onToggle={() => setOpen(open === d.session ? null : d.session)} />
              ))}
            </tbody>
          </table>
        )}
        {!day && <div className="blank">{error ? <b className="bad">{error}</b> : <span>Cargando…</span>}</div>}
        {day && day.devices.length === 0 && (
          <div className="blank"><Icon name="history" size={22} />
            <b>Todavía no se ha copiado nada hoy</b>
            <span>Cada dispositivo atendido aparece aquí con lo que se llevó.</span>
          </div>
        )}
        {day && day.devices.length > 0 && devices.length === 0 && <div className="blank"><b>Nada coincide con «{query}»</b></div>}
      </main>
    </>
  );
}

function Device({ d, open, query, onToggle }: { d: DayDevice; open: boolean; query: string; onToggle: () => void }) {
  const items = query && !d.name.toLowerCase().includes(query) ? d.items.filter(f => f.path.toLowerCase().includes(query)) : d.items;
  const kind = d.kind ? kindName(d.kind as DeviceKind) : '';
  return (
    <Fragment>
      <tr className={`tday${open ? ' open' : ''}`} onClick={onToggle} aria-expanded={open}>
        <td className="mute">{time(d.end)}</td>
        <td>
          <div className="cname">
            <Icon name={open ? 'chevronDown' : 'chevron'} size={12} />
            <Icon name={d.kind ? kindIcon(d.kind as DeviceKind) : 'disk'} size={14} />
            <span className="name" data-tip={`${kind}${kind ? ' · ' : ''}${time(d.start)} → ${time(d.end)} · ${d.root}`}>{d.name}</span>
            {d.errors > 0 && <span className="now bad">{d.errors} con error</span>}
          </div>
        </td>
        <td className="r">{d.files}</td>
        <td className="r">{formatBytes(d.bytes)}</td>
        <td className="r mute">{d.speed > 0 ? formatSpeed(d.speed) : '—'}</td>
      </tr>
      {open && items.map((f, i) => (
        <tr key={i} className={`tfile${f.failed ? ' bad' : ''}`}>
          <td className="mute">{time(f.at)}</td>
          <td><span className="fname" data-tip={f.reason ?? f.path}>{fileName(f.path)}</span>
            {f.failed ? <span className="now bad"> error</span> : null}</td>
          <td />
          <td className="r mute">{formatBytes(f.size)}</td>
          <td />
        </tr>
      ))}
    </Fragment>
  );
}
