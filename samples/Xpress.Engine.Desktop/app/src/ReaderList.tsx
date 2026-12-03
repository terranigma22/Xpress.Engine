import { formatBytes, formatSpeed, type ReaderState, type ReaderView, type TargetView } from './api';
import { FileRing } from './FileRing';
import { Icon } from './icons';
import { deviceName } from './model';

const waiting: Partial<Record<ReaderState, string>> = {
  waitingFreeRam: 'esperando RAM libre',
  waitingWriters: 'esperando a que escriban',
  waitingPaused: 'destinos en pausa',
  finished: 'leído, terminan de escribir',
};

/** Cada lector como un escritor más: su total, el círculo del fichero que lee, velocidad y por qué espera. */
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
        const pct = r.bytesTotal > 0 ? (100 * r.bytesRead) / r.bytesTotal : 0;
        const ids = r.targetIds;
        const to = ids.length === 1 ? `→ ${nameOf(ids[0])}` : ids.length > 1 ? `→ ${ids.length} destinos` : '';
        return (
          <div className="drow reader-row" key={`${r.root}#${r.targetId ?? ''}`}>
            <span className="dicon" style={{ color }}><Icon name="reading" size={18} /></span>
            <div className="dmain">
              <div className="l1">
                <span className="name" data-tip={r.root}>{r.name}</span>
                {to && <span className="mute">{to}</span>}
              </div>
              <div className="l2">
                <span className="pct" style={{ color }}>{Math.floor(pct)}%</span>
                <span>{formatBytes(r.bytesRead)}/{formatBytes(r.bytesTotal)}</span>
                <span>{r.filesRead}/{r.filesTotal}</span>
              </div>
            </div>
            <div className="dside">
              <div className="nums">
                <span data-tip="Velocidad de lectura">{formatSpeed(r.speed)}</span>
                <span className={wait ? 'warn' : ''}>{wait ?? 'leyendo'}</span>
                <b>{Math.floor(pct)}%</b>
              </div>
              {/* Como un escritor: el círculo es el fichero que lee (nombre y %, en el tooltip); la barra, el total. */}
              <div className="tline">
                {r.file && <span className="nowfile" data-tip={`${r.file} · ${Math.floor(filePct)}%`}>
                  <FileRing percent={filePct} color={color} label={r.file} />
                </span>}
                <div className="track"><i style={{ width: `${pct}%`, background: color }} /></div>
              </div>
            </div>
          </div>
        );
      })}
    </div>
  );
}
