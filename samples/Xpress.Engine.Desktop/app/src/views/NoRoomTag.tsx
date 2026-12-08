import { formatBytes, type TargetView } from '../api';
import { Icon } from '../icons';

/**
 * «No caben 12», en amarillo: hay ficheros de este destino que no cupieron en su espacio libre. Están
 * en su lista de trabajo y entran solos cuando hay sitio. Nada si no hay ninguno.
 */
export function NoRoomTag({ t }: { t: TargetView }) {
  if (!t.filesNoRoom) return null;
  const files = `${t.filesNoRoom} fichero${t.filesNoRoom === 1 ? '' : 's'}`;
  return (
    <span className="ntag" data-tip={`${files} (${formatBytes(t.bytesNoRoom)}) no caben en el espacio libre\nEstán en su lista de trabajo, en «No caben»\nEntran solos cuando haya sitio`}>
      <Icon name="hdd" size={11} />No caben {t.filesNoRoom}
    </span>
  );
}
