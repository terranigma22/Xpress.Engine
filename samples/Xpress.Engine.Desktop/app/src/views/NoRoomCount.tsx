import { formatBytes, type TargetView } from '../api';

/**
 * «63 no caben», en amarillo, junto a los ficheros, el espacio y el tiempo: hay ficheros de este
 * destino que no cupieron en su espacio libre. Están en su lista de trabajo y entran solos cuando hay
 * sitio. Nada si no hay ninguno.
 */
export function NoRoomCount({ t }: { t: TargetView }) {
  if (!t.filesNoRoom) return null;
  const files = `${t.filesNoRoom} fichero${t.filesNoRoom === 1 ? '' : 's'}`;
  return (
    <span className="nroom" data-tip={`${files} (${formatBytes(t.bytesNoRoom)}) no caben en el espacio libre\nEstán en su lista de trabajo, en «No caben»\nEntran solos cuando haya sitio`}>
      {t.filesNoRoom} no caben
    </span>
  );
}
