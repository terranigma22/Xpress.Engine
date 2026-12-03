import { formatBytes, formatClock, formatEta, formatSpeed } from '../api';
import { Icon } from '../icons';
import { NowFile } from '../FileRing';
import { StructureTag } from './StructureTag';
import { deliveredTip, deviceIcon, deviceName, itemClass, itemProps, nowText, deviceTip, shownBytes, shownFiles, stateColor, type ViewProps } from '../model';

/** Dos líneas por dispositivo, como el Copier y el Converter. */
export function DetailedList(p: ViewProps) {
  return (
    <div className="dlist" role="listbox" aria-multiselectable="true" aria-label="Destinos">
      {p.targets.map(t => {
        const color = stateColor[t.state];
        const dropping = p.dropIds?.includes(t.id);
        const worked = t.bytesTotal > 0 || t.filesTotal > 0;   // sin trabajo aún: nada de ceros
        const bytes = shownBytes(t);
        const files = shownFiles(t);
        return (
          <div key={t.id} role="option" className={itemClass(t, p, 'drow')} {...itemProps(t, p)}>
            <span className="dicon" style={{ color }}><Icon name={deviceIcon(t)} size={18} /></span>
            <div className="dmain">
              <div className="l1">
                <span className="name" data-tip={deviceTip(t)}>{deviceName(t)}</span>
                {t.device && <span className="mute">{[t.device.bus, t.device.format].filter(Boolean).join(' · ')} · {formatBytes(t.device.freeBytes)} libres</span>}
                <StructureTag t={t} p={p} />
              </div>
              <div className="l2">
                {worked && <>
                  <span className="pct" style={{ color }}>{Math.floor(t.percent)}%</span>
                  <span data-tip={deliveredTip(t)}>{formatBytes(bytes.done)}/{formatBytes(bytes.total)}</span>
                  <span data-tip={deliveredTip(t)}>{files.done}/{files.total}</span>
                  <span data-tip="Tiempo trabajando">{formatClock(t.elapsedSeconds)}</span>
                </>}
                {!(t.state === 'copy' && t.current && !dropping) &&
                  <span className={`now${dropping ? ' acc' : ''}`}>{dropping ? 'Soltar aquí' : nowText(t)}</span>}
              </div>
            </div>
            {worked ? <div className="dside">
              <div className="nums">
                <span data-tip="Velocidad media">{formatSpeed(t.speed)}</span>
                <span data-tip="Tiempo que queda">{t.state === 'copy' ? formatEta(t.etaSeconds) : '—'}</span>
                <b>{Math.floor(t.percent)}%</b>
              </div>
              <div className="tline">
                <NowFile current={t.state === 'copy' ? t.current : null} queued={t.queued} color={color} />
                <div className="track"><i style={{ width: `${t.percent}%`, background: color }} /></div>
              </div>
            </div> : <div />}
          </div>
        );
      })}
    </div>
  );
}
