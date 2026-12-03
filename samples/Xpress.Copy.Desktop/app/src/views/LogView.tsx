import type { FeedItem } from '../api';

/** Lo que va pasando, lo más reciente arriba. */
export function LogView({ feed }: { feed: FeedItem[] }) {
  return (
    <div className="page">
      <h2>Registro</h2>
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
