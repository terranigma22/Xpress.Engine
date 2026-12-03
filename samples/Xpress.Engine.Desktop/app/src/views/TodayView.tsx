import { useEffect, useMemo, useState } from 'react';
import { api, formatBytes, formatSpeed, type DayDevice, type DayView, type DeviceKind } from '../api';
import { Icon } from '../icons';
import { kindIcon, kindName } from '../model';

const time = (iso: string) => new Date(iso).toLocaleTimeString('es-ES', { hour: '2-digit', minute: '2-digit', hour12: false });
const kindOf = (k: string) => (k ? kindName(k as DeviceKind) : 'Sin tipo');
const iconOf = (k: string) => (k ? kindIcon(k as DeviceKind) : 'disk');

/** Lo hecho hoy: lo anota el engine fichero a fichero, así que sigue ahí tras un cierre o un apagón. */
export function TodayView({ fail }: { fail: (e: unknown) => void }) {
  const [day, setDay] = useState<DayView | null>(null);
  const [hour, setHour] = useState(0);
  const [query, setQuery] = useState('');
  const [open, setOpen] = useState<string | null>(null);

  useEffect(() => {
    let alive = true;
    const load = () => api.today().then(d => { if (alive) { setDay(d); setHour(new Date().getHours()); } }).catch(e => { if (alive) fail(e); });
    load();
    const timer = setInterval(load, 5000);
    return () => { alive = false; clearInterval(timer); };
  }, [fail]);

  const devices = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!day || !q) return day?.devices ?? [];
    return day.devices.filter(d => d.name.toLowerCase().includes(q) || d.items.some(f => f.path.toLowerCase().includes(q)));
  }, [day, query]);

  if (!day) return <div className="page"><p className="mute">Cargando…</p></div>;
  const t = day.totals;
  const title = new Date(`${day.date}T12:00:00`).toLocaleDateString('es-ES', { weekday: 'long', day: 'numeric', month: 'long' });

  return (
    <div className="page today">
      <h2>Hoy <span className="mute">· {title}</span></h2>
      {t.devices === 0 && t.errors === 0
        ? <p className="mute">Todavía no se ha copiado nada hoy.</p>
        : <>
          <div className="kpis">
            <Kpi label="Dispositivos" value={String(t.devices)} />
            <Kpi label="Ficheros" value={String(t.files)} />
            <Kpi label="Copiado" value={formatBytes(t.bytes)} />
            <Kpi label="Recopias" value={String(t.recopies)} tip="Ficheros que se volvieron a copiar al mismo dispositivo: no cuentan como entregas nuevas" />
            <Kpi label="Errores" value={String(t.errors)} tone={t.errors > 0 ? 'bad' : undefined} tip="Ficheros que fallaron y no se han copiado después" />
          </div>

          <Hours hourly={day.hourly} now={hour} />

          <div className="cols">
            <section>
              <h3>Por tipo</h3>
              {day.byKind.map(k => (
                <div className="trow" key={k.kind}>
                  <Icon name={iconOf(k.kind)} size={14} />
                  <span className="tname">{kindOf(k.kind)}</span>
                  <span className="mute">{k.devices} disp.</span>
                  <span className="tnum">{formatBytes(k.bytes)}</span>
                </div>
              ))}
            </section>
            <section>
              <h3>Lo más copiado</h3>
              {day.top.length === 0 && <p className="mute">—</p>}
              {day.top.map(f => (
                <div className="trow" key={f.name} data-tip={`${f.files} ficheros · ${formatBytes(f.bytes)}`}>
                  <Icon name="folder" size={14} />
                  <span className="tname">{f.name}</span>
                  <span className="tnum">{f.devices} disp.</span>
                </div>
              ))}
            </section>
          </div>

          <div className="thead">
            <h3>Dispositivos atendidos</h3>
            <label className="search">
              <Icon name="search" size={13} />
              <input value={query} onChange={e => setQuery(e.target.value)} placeholder="Buscar" aria-label="Buscar dispositivo o fichero" />
            </label>
          </div>
          <div className="tdevs">
            {devices.length === 0 && <p className="mute">Nada coincide.</p>}
            {devices.map(d => (
              <Device key={d.session} d={d} open={open === d.session} query={query.trim().toLowerCase()}
                onToggle={() => setOpen(open === d.session ? null : d.session)} />
            ))}
          </div>
        </>}
    </div>
  );
}

function Kpi({ label, value, tone, tip }: { label: string; value: string; tone?: string; tip?: string }) {
  return (
    <div className="kpi" data-tip={tip}>
      <small>{label}</small>
      <b className={tone}>{value}</b>
    </div>
  );
}

/** Lo copiado por hora, de la primera hora con actividad a la hora actual. */
function Hours({ hourly, now }: { hourly: number[]; now: number }) {
  const first = hourly.findIndex(b => b > 0);
  if (first < 0) return null;
  const last = Math.max(now, hourly.findLastIndex(b => b > 0));
  const hours = hourly.slice(first, last + 1);
  const max = Math.max(...hours);
  return (
    <section className="hours" aria-label="Copiado por hora">
      {hours.map((b, i) => (
        <div key={first + i} className="hour" data-tip={`${first + i}:00 · ${formatBytes(b)}`}>
          <span style={{ height: `${b > 0 ? Math.max(4, (b / max) * 100) : 0}%` }} />
          <small>{first + i}</small>
        </div>
      ))}
    </section>
  );
}

function Device({ d, open, query, onToggle }: { d: DayDevice; open: boolean; query: string; onToggle: () => void }) {
  const items = query && !d.name.toLowerCase().includes(query) ? d.items.filter(f => f.path.toLowerCase().includes(query)) : d.items;
  return (
    <div className={`tdev${open ? ' open' : ''}`}>
      <button className="tdrow" onClick={onToggle} aria-expanded={open}>
        <Icon name={open ? 'chevronDown' : 'chevron'} size={13} />
        <Icon name={iconOf(d.kind)} size={15} />
        <span className="tname">{d.name}<small>{kindOf(d.kind)} · {time(d.start)} → {time(d.end)}</small></span>
        <span className="tnum">{d.files} fich.</span>
        <span className="tnum">{formatBytes(d.bytes)}</span>
        <span className="tnum mute">{d.speed > 0 ? formatSpeed(d.speed) : ''}</span>
        <span className="tflags">
          {d.recopies > 0 && <span className="mute" data-tip="Recopias">↻ {d.recopies}</span>}
          {d.errors > 0 && <span className="bad" data-tip="Errores">⚠ {d.errors}</span>}
        </span>
      </button>
      {open && (
        <div className="tfiles">
          {items.map((f, i) => (
            <div key={i} className={`tfile${f.failed ? ' bad' : ''}`} data-tip={f.reason ?? f.path}>
              <time>{time(f.at)}</time>
              <span className="tname">{f.path}</span>
              <span className="mute">{f.failed ? 'error' : f.repeat ? 'recopia' : ''}</span>
              <span className="tnum">{formatBytes(f.size)}</span>
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
