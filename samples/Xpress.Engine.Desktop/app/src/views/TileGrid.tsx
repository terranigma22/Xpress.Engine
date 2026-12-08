import { NowFile } from '../FileRing';
import { formatEta, formatSpeed, speedTip } from '../api';
import { StructureTag } from './StructureTag';
import { PriorityTag } from './PriorityTag';
import { RemoteTag } from './RemoteTag';
import { NoRoomCount } from './NoRoomCount';
import { Icon } from '../icons';
import { revealTip } from '../platform';
import { deviceIcon, deviceName, itemClass, itemProps, nowText, deviceTip, shownFiles, stateColor, stateLabel, type ViewProps } from '../model';

/** Casilleros: una ficha por dispositivo, para ver muchos a la vez. */
export function TileGrid(p: ViewProps) {
  return (
    <div className="tiles" role="listbox" aria-multiselectable="true" aria-label="Destinos">
      {p.targets.map(t => {
        const color = stateColor[t.state];
        const dropping = p.dropIds?.includes(t.id);
        return (
          <div key={t.id} role="option" className={itemClass(t, p, 'tile')} {...itemProps(t, p)}>
            <div className="thead">
              <button className="sicon" style={{ color: color }} data-tip={revealTip} aria-label={revealTip}
                    onClick={e => { e.stopPropagation(); p.onReveal(t.id); }} onDoubleClick={e => e.stopPropagation()}>
                    <Icon name={deviceIcon(t)} size={15} />
                  </button>
              <span className="name" data-tip={deviceTip(t)}>{deviceName(t)}</span>
                <RemoteTag t={t} />
              <PriorityTag t={t} />
              <StructureTag t={t} p={p} />
              <b>{t.bytesTotal > 0 ? `${Math.floor(t.percent)}%` : ''}</b>
            </div>
            <div className="tline">
              <NowFile current={t.state === 'copy' ? t.current : null} queued={t.queued} color={color} />
              <div className="track"><i style={{ width: `${t.percent}%`, background: color }} /></div>
            </div>
            <div className="tfoot">
              {dropping ? <span className="acc">Soltar aquí</span> : <>
                <span data-tip={t.state === 'copy' ? speedTip(t) : undefined}>{t.state === 'copy' ? formatSpeed(t.currentSpeed) : t.state === 'done' || t.state === 'idle' ? '' : stateLabel[t.state]}</span>
                <span>{t.state === 'copy' ? formatEta(t.etaSeconds) : t.filesTotal ? `${shownFiles(t).done}/${shownFiles(t).total}` : ''}</span>
                <NoRoomCount t={t} />
              </>}
            </div>
            {t.state === 'copy' && !t.current && <div className="tnow">{nowText(t)}</div>}
          </div>
        );
      })}
    </div>
  );
}
