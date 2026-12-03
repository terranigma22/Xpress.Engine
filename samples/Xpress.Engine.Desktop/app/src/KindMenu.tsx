import { api, type DeviceKind } from './api';
import { Icon } from './icons';
import { kindName, kinds } from './model';

/**
 * «Tipo de dispositivo» en un menú de clic derecho: elegir otro tipo hace que el dispositivo se
 * comporte como ese (estructura, lectura, escritura). Elegir el detectado deshace el cambio.
 */
export function KindMenuItems({ device, onDone, fail }: {
  device: { id: string; kind: DeviceKind; detectedKind: DeviceKind };
  onDone: () => void;
  fail: (e: unknown) => void;
}) {
  const pick = (kind: DeviceKind) => {
    api.setDeviceKind(device.id, kind === device.detectedKind ? null : kind).catch(fail);
    onDone();
  };
  return (
    <>
      <div className="menu-title">Tipo de dispositivo</div>
      {kinds.map(k => (
        <button key={k.kind} role="menuitemradio" aria-checked={device.kind === k.kind} onClick={() => pick(k.kind)}>
          <Icon name={device.kind === k.kind ? 'check' : k.icon} size={13} />
          {kindName(k.kind)}{k.kind === device.detectedKind ? <small className="mute"> · detectado</small> : null}
        </button>
      ))}
    </>
  );
}
