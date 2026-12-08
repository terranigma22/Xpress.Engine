import type { TargetView } from '../api';
import { Icon } from '../icons';
import { isRemote } from '../model';

/** «ALEX-PC»: el disco es de otro equipo de la red; la copia va por la red. Nada si es de este. */
export function RemoteTag({ t }: { t: TargetView }) {
  if (!t.device || !isRemote(t.device)) return null;
  const computer = t.name.split(' · ').slice(1).join(' · ');
  return (
    <span className="rtag" data-tip={`Disco de ${computer}, otro equipo de la red\nLa copia va por la red: tan rápida como ella`}>
      <Icon name="net" size={11} />{computer}
    </span>
  );
}
