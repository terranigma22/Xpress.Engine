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

/** Cada lector como un proceso más, con sus datos: fichero, lo leído, velocidad y por qué espera. */
export function ReaderList({ readers, targets }: { readers: ReaderView[]; targets: TargetView[] }) {
  if (readers.length === 0) return null;
  const nameOf = (id: number) => { const t = targets.find(x => x.id === id); return t ? deviceName(t) : `#${id}`; };
  return (
    <div className="rlist" aria-label="Lectores">
      {readers.map(r => {
        const wait = waiting[r.state];
        const color = wait ? 'var(--warn)' : 'var(--ok)';
        const filePct = r.fileLength > 0 ? (100 * r.fileRead) / r.fileLength : 0;
        const ids = r.isIsolated && r.targetId != null ? [r.targetId] : r.targetIds;   // el aislado siempre lee para su destino
        const to = ids.length === 1 ? `→ ${nameOf(ids[0])}` : ids.length > 1 ? `→ ${ids.length} destinos` : '';
        return (
          <div className="drow reader-row" key={`${r.root}#${r.targetId ?? ''}`} data-tip={r.root}>
            <span className="dicon" style={{ color }}><Icon name="reading" size={18} /></span>
            <div className="dmain">
              <div className="l1">
                <span className="name">{r.name}</span>
                <span className="rtag">{r.isIsolated ? 'aislado' : 'compartido'}</span>
                {to && <span className="mute">{to}</span>}
              </div>
              <div className="l2">
                {r.file && <span className="nowfile" data-tip={`${r.file} · ${Math.floor(filePct)}%`}>
                  <FileRing percent={filePct} color={color} label={r.file} />
                  <span className="fname">{r.file}</span>
                  <span className="fpct">{formatBytes(r.fileRead)}/{formatBytes(r.fileLength)}</span>
                </span>}
                <span>{formatBytes(r.bytesRead)} leídos</span>
                <span>{r.filesRead} {r.filesRead === 1 ? 'fichero' : 'ficheros'}</span>
              </div>
            </div>
            <div className="dside">
              <div className="nums">
                <span data-tip="Velocidad de lectura">{formatSpeed(r.speed)}</span>
                <span className={wait ? 'warn' : ''}>{wait ?? 'leyendo'}</span>
              </div>
              <div className="track"><i style={{ width: `${filePct}%`, background: color }} /></div>
            </div>
          </div>
        );
      })}
    </div>
  );
}
