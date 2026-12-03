import { formatBytes, formatSpeed, type ReaderState, type ReaderView, type TargetView } from './api';
import { Icon } from './icons';
import { deviceName } from './model';

const waiting: Partial<Record<ReaderState, string>> = {
  waitingFreeRam: 'esperando RAM libre',
  waitingWriters: 'esperando a que escriban',
  waitingPaused: 'destinos en pausa',
  finished: 'leído, terminan de escribir',
};

/** Cada lector como un proceso más, con sus datos: fichero, lo leído, velocidad y por qué espera. */
export function ReaderList({ readers: all, targets }: { readers: ReaderView[]; targets: TargetView[] }) {
  // Solo los compartidos: el lector aislado es parte de su destino y no se muestra aparte.
  const readers = all.filter(r => !r.isIsolated);
  if (readers.length === 0) return null;
  const nameOf = (id: number) => { const t = targets.find(x => x.id === id); return t ? deviceName(t) : `#${id}`; };
  return (
    <div className="rlist" aria-label="Lectores">
      {readers.map(r => {
        const wait = waiting[r.state];
        const color = wait ? 'var(--warn)' : 'var(--ok)';
        const filePct = r.fileLength > 0 ? (100 * r.fileRead) / r.fileLength : 0;
        const ids = r.targetIds;
        const to = ids.length === 1 ? `→ ${nameOf(ids[0])}` : ids.length > 1 ? `→ ${ids.length} destinos` : '';
        return (
          <div className="drow reader-row" key={`${r.root}#${r.targetId ?? ''}`} data-tip={r.root}>
            <span className="dicon" style={{ color }}><Icon name="reading" size={18} /></span>
            <div className="dmain">
              <div className="l1">
                <span className="name">{r.name}</span>
                {to && <span className="mute">{to}</span>}
              </div>
              <div className="l2">
                <span>{formatBytes(r.bytesRead)} leídos</span>
                <span>{r.filesRead} {r.filesRead === 1 ? 'fichero' : 'ficheros'}</span>
              </div>
            </div>
            <div className="dside">
              <div className="nums">
                <span data-tip="Velocidad de lectura">{formatSpeed(r.speed)}</span>
                <span className={wait ? 'warn' : ''}>{wait ?? 'leyendo'}</span>
              </div>
              {/* La barra del lector es la del fichero que lee (no tiene un total); el fichero, en el tooltip. */}
              <div className="track" data-tip={r.file ? `${r.file} · ${Math.floor(filePct)}%` : undefined}><i style={{ width: `${filePct}%`, background: color }} /></div>
            </div>
          </div>
        );
      })}
    </div>
  );
}
