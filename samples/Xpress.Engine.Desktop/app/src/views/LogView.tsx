import { useState } from 'react';
import { api, type FeedItem, type SessionView } from '../api';
import { systemExplorer } from '../platform';
import { Icon } from '../icons';
import { SavedSessions } from '../Recovery';

type Level = FeedItem['level'];

/** Filtros del registro: qué tipo de línea se ve. */
const kinds: { key: 'all' | 'bad' | 'warn' | 'ok'; label: string; levels?: Level[] }[] = [
  { key: 'all', label: 'Todo' },
  { key: 'bad', label: 'Errores', levels: ['bad'] },
  { key: 'warn', label: 'Avisos', levels: ['warn'] },
  { key: 'ok', label: 'Copiados', levels: ['ok'] },
];

/** Las sesiones guardadas (si hay) y lo que va pasando, lo más reciente arriba. */
export function LogView({ feed, sessions, onSessionsChange, fail }: {
  feed: FeedItem[];
  sessions: SessionView[];
  onSessionsChange: () => void;
  fail: (e: unknown) => void;
}) {
  const [kind, setKind] = useState<(typeof kinds)[number]['key']>('all');
  const [query, setQuery] = useState('');
  const [exporting, setExporting] = useState(false);
  const levels = kinds.find(k => k.key === kind)?.levels;
  const q = query.trim().toLowerCase();
  const shown = feed.filter(f => (!levels || levels.includes(f.level)) && (!q || f.text.toLowerCase().includes(q)));
  const count = (k: (typeof kinds)[number]) => (k.levels ? feed.filter(f => k.levels!.includes(f.level)).length : feed.length);

  return (
    <div className="page">
      <SavedSessions sessions={sessions} onChange={onSessionsChange} fail={fail} />
      <h2 className={sessions.length > 0 ? 'sp' : undefined}>Registro</h2>
      <div className="logbar" role="group" aria-label="Filtrar el registro">
        {kinds.map(k => (
          <button key={k.key} className={`chip${kind === k.key ? ' on' : ''}${k.key === 'bad' && count(k) > 0 ? ' bad' : ''}`}
            aria-pressed={kind === k.key} onClick={() => setKind(k.key)}>
            {k.label} <b>{count(k)}</b>
          </button>
        ))}
        <div className="search"><Icon name="search" size={13} />
          <input placeholder="Buscar" value={query} onChange={e => setQuery(e.target.value)}
            onKeyDown={e => e.key === 'Escape' && setQuery('')} aria-label="Buscar en el registro" /></div>
        <button className="chip export" data-tip={`Guarda el registro de los últimos días en Descargas\ny lo muestra en ${systemExplorer}, para enviarlo si hay problemas`}
          data-tip-end="" disabled={exporting} onClick={() => {
            setExporting(true);
            api.exportLog().catch(fail).finally(() => setExporting(false));
          }}><Icon name="download" size={14} />Exportar</button>
      </div>
      {shown.length === 0 && <p className="mute">{feed.length === 0 ? 'Nada todavía.' : 'Nada con este filtro.'}</p>}
      <div className="loglist">
        {shown.map(f => (
          <div key={f.seq} className="logrow">
            <time>{new Date(f.at).toLocaleTimeString('es-ES', { hour12: false })}</time>
            <span className={f.level}>{f.text}</span>
          </div>
        ))}
      </div>
    </div>
  );
}
