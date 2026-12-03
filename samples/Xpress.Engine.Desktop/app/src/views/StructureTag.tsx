import type { TargetView } from '../api';
import { Icon } from '../icons';
import type { ViewProps } from '../model';

/** La estructura que se le aplicará a este dispositivo (la de su categoría). */
export function StructureTag({ t, p, withLabel }: { t: TargetView; p: ViewProps; withLabel?: boolean }) {
  const s = p.structureFor?.(t);
  if (!s) return null;
  return (
    <span className="stag" data-tip={`Estructura (${s.category}): ${s.label}`}>
      <Icon name={s.icon} size={12} />{withLabel && <span>{s.label}</span>}
    </span>
  );
}
