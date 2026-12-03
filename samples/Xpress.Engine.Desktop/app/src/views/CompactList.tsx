import { NowFile } from '../FileRing';
import { formatEta, formatSpeed } from '../api';
import { StructureTag } from './StructureTag';
import { deliveredTip, deviceName, itemClass, itemProps, nowText, deviceTip, shownFiles, stateColor, type ViewProps } from '../model';

/** Una línea por dispositivo: caben más, con lo justo a la vista. */
export function CompactList(p: ViewProps) {
  return (
    <table className="clist" aria-label="Destinos" aria-multiselectable="true">
      <colgroup><col /><col className="c-prog" /><col className="c-speed" /><col className="c-eta" /><col className="c-files" /></colgroup>
      <thead><tr><th>Destino</th><th>Progreso</th><th className="r">Media</th><th className="r">Quedan</th><th className="r">Ficheros</th></tr></thead>
      <tbody>
        {p.targets.map(t => {
          const dropping = p.dropIds?.includes(t.id);
          return (
            
              <tr key={t.id} className={itemClass(t, p, '')} {...itemProps(t, p)}>
                <td>
                  <div className="cname">
                    <span className="dot" style={{ background: stateColor[t.state] }} />
                    <span className="name" data-tip={deviceTip(t)}>{deviceName(t)}</span>
                    <StructureTag t={t} p={p} />
                    {!(t.state === 'copy' && t.current && !dropping) &&
                      <span className={`now${dropping ? ' acc' : ''}`}>{dropping ? 'Soltar aquí' : nowText(t)}</span>}
                  </div>
                </td>
                <td><div className="prog"><NowFile current={t.state === 'copy' ? t.current : null} queued={t.queued} color={stateColor[t.state]} /><div className="track"><i style={{ width: `${t.percent}%`, background: stateColor[t.state] }} /></div>
                  <b>{t.bytesTotal > 0 ? `${Math.floor(t.percent)}%` : ''}</b></div></td>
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
