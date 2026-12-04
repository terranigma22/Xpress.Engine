import { NowFile } from '../FileRing';
import { formatEta, formatSpeed } from '../api';
import { StructureTag } from './StructureTag';
import { PriorityTag } from './PriorityTag';
import { deliveredTip, deviceName, itemClass, itemProps, nowText, deviceTip, shownFiles, stateColor, type ViewProps } from '../model';

/** Una línea por dispositivo: caben más, con lo justo a la vista. */
export function CompactList(p: ViewProps) {
  return (
    <table className="clist" aria-label="Destinos" aria-multiselectable="true">
      <colgroup><col /><col className="c-now" /><col className="c-prog" /><col className="c-speed" /><col className="c-eta" /><col className="c-files" /></colgroup>
      <thead><tr><th>Destino</th><th className="cnow">Actual</th><th className="c">Progreso</th><th className="r">Media</th><th className="r">Quedan</th><th className="r">Ficheros</th></tr></thead>
      <tbody>
        {p.targets.map(t => {
          const dropping = p.dropIds?.includes(t.id);
          return (
            
              <tr key={t.id} className={itemClass(t, p, '')} {...itemProps(t, p)}>
                <td>
                  <div className="cname">
                    <span className="dot" style={{ background: stateColor[t.state] }} />
                    <span className="name" data-tip={deviceTip(t)}>{deviceName(t)}</span>
                    <PriorityTag t={t} />
                    <StructureTag t={t} p={p} />
                    {!(t.state === 'copy' && t.current && !dropping) &&
                      <span className={`now${dropping ? ' acc' : ''}`}>{dropping ? 'Soltar aquí' : nowText(t)}</span>}
                  </div>
                </td>
                <td className="cnow"><NowFile current={t.state === 'copy' && !dropping ? t.current : null} queued={t.queued} color={stateColor[t.state]} /></td>
                <td>
                  <div className="pbar" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.floor(t.percent)}>
                    <i style={{ width: `${t.bytesTotal > 0 ? t.percent : 0}%`, background: stateColor[t.state] }} />
                    <b>{t.bytesTotal > 0 ? `${Math.floor(t.percent)}%` : ''}</b>
                  </div>
                </td>
                <td className="r">{formatSpeed(t.speed)}</td>
                <td className="r">{t.state === 'copy' ? formatEta(t.etaSeconds) : '—'}</td>
                <td className="r" data-tip={deliveredTip(t)}>{t.filesTotal ? `${shownFiles(t).done}/${shownFiles(t).total}` : '—'}</td>
              </tr>
            
          );
        })}
      </tbody>
    </table>
  );
}
