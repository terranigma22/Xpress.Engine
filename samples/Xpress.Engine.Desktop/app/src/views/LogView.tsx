import type { FeedItem, SessionView } from '../api';
import { SavedSessions } from '../Recovery';

/** Las sesiones guardadas (si hay) y lo que va pasando, lo más reciente arriba. */
export function LogView({ feed, sessions, onSessionsChange, fail }: {
  feed: FeedItem[];
  sessions: SessionView[];
  onSessionsChange: () => void;
  fail: (e: unknown) => void;
}) {
  return (
    <div className="page">
      <SavedSessions sessions={sessions} onChange={onSessionsChange} fail={fail} />
      <h2 className={sessions.length > 0 ? 'sp' : undefined}>Registro</h2>
      {feed.length === 0 && <p className="mute">Nada todavía.</p>}
      <div className="loglist">
        {feed.map(f => (
          <div key={f.seq} className="logrow">
            <time>{new Date(f.at).toLocaleTimeString('es-ES', { hour12: false })}</time>
            <span className={f.level}>{f.text}</span>
          </div>
        ))}
      </div>
    </div>
  );
}
