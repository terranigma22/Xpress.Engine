import { formatBytes, formatClock, formatEta, formatSpeed, shownSpeed, speedTip } from '../api';
import { Icon } from '../icons';
import { NowFile, RamRing } from '../FileRing';
import { StructureTag } from './StructureTag';
import { PriorityTag } from './PriorityTag';
import { RemoteTag } from './RemoteTag';
import { IndexPulse, iconTip } from './IndexPulse';
import { NoRoomCount } from './NoRoomCount';
import { revealTip } from '../platform';
import { deliveredTip, ramTip, shownFree, spaceTip, targetFree, targetSpace, deviceDescription, deviceIcon, deviceName, itemClass, itemProps, nowText, deviceTip, shownBytes, shownFiles, stateColor, type ViewProps } from '../model';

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
        const free = shownFree(t);
        return (
          <div key={t.id} role="option" className={itemClass(t, p, 'drow')} {...itemProps(t, p)}>
            <button className="dicon" style={{ color }} data-tip={iconTip(t, revealTip)} aria-label={iconTip(t, revealTip)}
              onClick={e => { e.stopPropagation(); p.onReveal(t.id); }} onDoubleClick={e => e.stopPropagation()}>
              <IndexPulse t={t} /><Icon name={deviceIcon(t)} size={18} />
            </button>
            <div className="dmain">
              <div className="l1">
                <span className="name" data-tip={deviceTip(t)}>{deviceName(t)}</span>
                <RemoteTag t={t} />
                {worked && t.device && free && <span className="mute" data-tip={free.after ? `Lo que quedará libre al terminar lo que tiene en cola\nAhora: ${formatBytes(targetFree(t) ?? 0)} libres` : undefined}>
                  {[t.device.bus, t.device.format].filter(Boolean).join(' · ')} · {formatBytes(free.bytes)} {free.after ? 'libres al terminar' : 'libres'}</span>}
                <PriorityTag t={t} />
                <StructureTag t={t} p={p} />
              </div>
              <div className="l2">
                {worked && <>
                  <span data-tip={deliveredTip(t)}>{formatBytes(bytes.done)}/{formatBytes(bytes.total)}</span>
                  <span data-tip={deliveredTip(t)}>{files.done}/{files.total}</span>
                  <span data-tip={speedTip(t)}>{formatClock(t.elapsedSeconds)}</span>
                </>}
                <NoRoomCount t={t} />
                {/* Sin trabajo aún: qué es el dispositivo, en vez de una línea vacía. */}
                {!worked && !dropping && !nowText(t) && <span className="now">{t.device ? deviceDescription(t.device) : 'Listo para copiar'}</span>}
                {!(t.state === 'copy' && t.current && !dropping) && (worked || dropping || nowText(t)) &&
                  <span className={`now${dropping ? ' acc' : ''}`}>{dropping ? 'Soltar aquí' : nowText(t)}</span>}
              </div>
            </div>
            {worked ? <div className="dside">
              <div className="nums">
                <span data-tip={speedTip(t)}>{formatSpeed(shownSpeed(t))}</span>
                <span data-tip={speedTip(t)}>{t.state === 'copy' ? formatEta(t.etaSeconds) : '—'}</span>
                <b>{Math.floor(t.percent)}%</b>
                <span className="spd" data-tip={ramTip(t)}>
                  <RamRing used={t.ramInUse} limit={t.ramLimit} />
                </span>
              </div>
              <div className="tline">
                <NowFile current={t.state === 'copy' ? t.current : null} queued={t.queued} color={color} />
                <div className="track"><i style={{ width: `${t.percent}%`, background: color }} /></div>
              </div>
            </div> : (() => {
              // Sin trabajo aún: cuánto cabe (la barra es lo ocupado, en gris: no es progreso).
              const space = targetSpace(t);
              return space && space.totalBytes > 0 ? <div className="dside" data-tip={spaceTip(space)}>
                <div className="nums"><span>{formatBytes(space.freeBytes)} libres de {formatBytes(space.totalBytes)}</span></div>
                <div className="tline"><span className="nowslot" /><div className="track"><i className="used" style={{ width: `${100 * (1 - space.freeBytes / space.totalBytes)}%` }} /></div></div>
              </div> : <div />;
            })()}
          </div>
        );
      })}
    </div>
  );
}
