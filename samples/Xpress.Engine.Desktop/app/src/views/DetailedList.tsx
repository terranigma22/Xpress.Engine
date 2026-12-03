import { formatBytes, formatClock, formatEta, formatSpeed } from '../api';
import { Icon } from '../icons';
import { NowFiles } from '../FileRing';
import { StructureTag } from './StructureTag';
import { deviceIcon, deviceName, itemClass, itemProps, nowText, deviceTip, stateColor, type ViewProps } from '../model';

/** Dos líneas por dispositivo, como el Copier y el Converter. */
export function DetailedList(p: ViewProps) {
  return (
    <div className="dlist" role="listbox" aria-multiselectable="true" aria-label="Destinos">
      {p.targets.map(t => {
        const color = stateColor[t.state];
        const dropping = p.dropIds?.includes(t.id);
        const worked = t.bytesTotal > 0 || t.filesTotal > 0;   // sin trabajo aún: nada de ceros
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
                  <span>{formatBytes(t.bytesDone)}/{formatBytes(t.bytesTotal)}</span>
                  <span>{t.filesDone}/{t.filesTotal}</span>
                  <span data-tip="Tiempo trabajando">{formatClock(t.elapsedSeconds)}</span>
                  {t.filesRecopying > 0 && <span className="acc" data-tip="Ya se habían entregado: se copian otra vez pero no cuentan">recopiando {t.filesRecopying}</span>}
                </>}
                {!dropping && t.state === 'copy' && t.now.length > 0
                  ? <NowFiles files={t.now} color={color} />
                  : <span className={`now${dropping ? ' acc' : ''}`}>{dropping ? 'Soltar aquí' : nowText(t)}</span>}
              </div>
            </div>
            {worked ? <div className="dside">
              <div className="nums">
                <span data-tip="Velocidad media">{formatSpeed(t.speed)}</span>
                <span data-tip="Tiempo que queda">{t.state === 'copy' ? formatEta(t.etaSeconds) : '—'}</span>
                <b>{Math.floor(t.percent)}%</b>
              </div>
              <div className="track"><i style={{ width: `${t.percent}%`, background: color }} /></div>
            </div> : <div />}
          </div>
        );
      })}
    </div>
  );
}
