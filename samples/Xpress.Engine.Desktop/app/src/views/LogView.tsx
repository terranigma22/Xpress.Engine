import { useState } from 'react';
import { api, formatTime, type FeedItem, type SessionView } from '../api';
import { systemExplorer } from '../platform';
import { Icon } from '../icons';
import { SavedSessions } from '../Recovery';
import { FilterMenu } from '../FilterMenu';

type Level = FeedItem['level'];

/** Filtros del registro: qué tipo de línea se ve. */
const kinds: { key: 'all' | 'bad' | 'warn' | 'ok'; label: string; icon: 'list' | 'x' | 'alert' | 'check'; levels?: Level[] }[] = [
  { key: 'all', label: 'Todo', icon: 'list' },
  { key: 'bad', label: 'Errores', icon: 'x', levels: ['bad'] },
  { key: 'warn', label: 'Avisos', icon: 'alert', levels: ['warn'] },
  { key: 'ok', label: 'Copiados', icon: 'check', levels: ['ok'] },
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
    <div className="page wide">
      <SavedSessions sessions={sessions} onChange={onSessionsChange} fail={fail} />
      <div className={`loghead${sessions.length > 0 ? ' sp' : ''}`}>
        <h2>Registro</h2>
        <button className="dbtn export" data-tip={`Guarda en Descargas un .zip para enviarlo si hay problemas\ny lo muestra en ${systemExplorer}. Incluye el registro y lo copiado\nde los últimos 7 días (con nombres de ficheros y rutas) y los ajustes`}
          data-tip-end="" disabled={exporting} onClick={() => {
            setExporting(true);
            api.exportLog().catch(fail).finally(() => setExporting(false));
          }}><Icon name="download" size={15} />Exportar</button>
      </div>
      <div className="logbar" role="group" aria-label="Filtrar el registro">
        <FilterMenu label="Mostrar" value={kind} onChange={setKind}
          options={kinds.map(k => ({
            key: k.key, label: k.label, icon: k.icon, count: count(k),
            tone: k.key === 'bad' && count(k) > 0 ? 'bad' as const : k.key === 'warn' && count(k) > 0 ? 'warn' as const : k.key === 'ok' ? 'ok' as const : undefined,
          }))} />
        <div className="search"><Icon name="search" size={13} />
          <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} placeholder="Buscar" value={query} onChange={e => setQuery(e.target.value)}
            onKeyDown={e => e.key === 'Escape' && setQuery('')} aria-label="Buscar en el registro" /></div>
      </div>
      {shown.length === 0 && <p className="mute">{feed.length === 0 ? 'Nada todavía.' : 'Nada con este filtro.'}</p>}
      <div className="loglist">
        {shown.map(f => (
          <div key={f.seq} className="logrow">
            <time>{formatTime(f.at, true)}</time>
            <span className={f.level}>{f.text}</span>
          </div>
        ))}
      </div>
    </div>
  );
}
