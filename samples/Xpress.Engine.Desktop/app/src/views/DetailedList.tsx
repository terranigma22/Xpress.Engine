import { formatBytes, formatClock, formatEta, formatSpeed } from '../api';
import { Icon } from '../icons';
import { NowFile, RamRing } from '../FileRing';
import { StructureTag } from './StructureTag';
import { PriorityTag } from './PriorityTag';
import { revealTip } from '../platform';
import { deliveredTip, deviceDescription, deviceIcon, deviceName, itemClass, itemProps, nowText, deviceTip, shownBytes, shownFiles, stateColor, type ViewProps } from '../model';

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
            <button className="dicon" style={{ color }} data-tip={revealTip} aria-label={revealTip}
              onClick={e => { e.stopPropagation(); p.onReveal(t.id); }} onDoubleClick={e => e.stopPropagation()}>
              <Icon name={deviceIcon(t)} size={18} />
            </button>
            <div className="dmain">
              <div className="l1">
                <span className="name" data-tip={deviceTip(t)}>{deviceName(t)}</span>
                {worked && t.device && <span className="mute">{[t.device.bus, t.device.format].filter(Boolean).join(' · ')} · {formatBytes(t.device.freeBytes)} libres</span>}
                <PriorityTag t={t} />
                <StructureTag t={t} p={p} />
              </div>
              <div className="l2">
                {worked && <>
                  <span data-tip={deliveredTip(t)}>{formatBytes(bytes.done)}/{formatBytes(bytes.total)}</span>
                  <span data-tip={deliveredTip(t)}>{files.done}/{files.total}</span>
                  <span data-tip="Tiempo trabajando">{formatClock(t.elapsedSeconds)}</span>
                </>}
                {/* Sin trabajo aún: qué es el dispositivo, en vez de una línea vacía. */}
                {!worked && !dropping && !nowText(t) && <span className="now">{t.device ? deviceDescription(t.device) : 'Listo para copiar'}</span>}
                {!(t.state === 'copy' && t.current && !dropping) && (worked || dropping || nowText(t)) &&
                  <span className={`now${dropping ? ' acc' : ''}`}>{dropping ? 'Soltar aquí' : nowText(t)}</span>}
              </div>
            </div>
            {worked ? <div className="dside">
              <div className="nums">
                <span data-tip="Velocidad media">{formatSpeed(t.speed)}</span>
                <span data-tip="Tiempo que queda">{t.state === 'copy' ? formatEta(t.etaSeconds) : '—'}</span>
                <b>{Math.floor(t.percent)}%</b>
                <span className="spd" data-tip={`RAM: ${formatBytes(t.ramInUse)} de ${formatBytes(t.ramLimit)} leídos esperando a escribirse aquí${t.ramLimit > 0 && t.ramInUse >= 0.95 * t.ramLimit ? '\nLleno: el destino es el lento' : ''}`}>
                  <RamRing used={t.ramInUse} limit={t.ramLimit} />
                </span>
              </div>
              <div className="tline">
                <NowFile current={t.state === 'copy' ? t.current : null} queued={t.queued} color={color} />
                <div className="track"><i style={{ width: `${t.percent}%`, background: color }} /></div>
              </div>
            </div> : t.device && t.device.totalBytes > 0 ? <div className="dside" data-tip={`${formatBytes(t.device.totalBytes - t.device.freeBytes)} ocupados de ${formatBytes(t.device.totalBytes)}`}>
              {/* Sin trabajo aún: cuánto cabe (la barra es lo ocupado, en gris: no es progreso). */}
              <div className="nums"><span>{formatBytes(t.device.freeBytes)} libres de {formatBytes(t.device.totalBytes)}</span></div>
              <div className="tline"><span className="nowslot" /><div className="track"><i className="used" style={{ width: `${100 * (1 - t.device.freeBytes / t.device.totalBytes)}%` }} /></div></div>
            </div> : <div />}
          </div>
        );
      })}
    </div>
  );
}
