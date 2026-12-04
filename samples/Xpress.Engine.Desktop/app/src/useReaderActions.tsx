import { useState, type ReactNode } from 'react';
import { api, type Device, type ReaderHelperView, type ReaderView, type SwitchReaderResult } from './api';
import { Confirm } from './Confirm';

/**
 * Las acciones de lector que comparten los botones de abajo y el menú contextual de la lista de
 * lectores: cambiar de lector y ayudantes, con sus avisos si el engine dice que no.
 */
export function useReaderActions(fail: (e: unknown) => void) {
  const [busy, setBusy] = useState(false);
  const [refused, setRefused] = useState<{ reader: string; to: string; result: SwitchReaderResult } | null>(null);
  const [helpRefused, setHelpRefused] = useState<string | null>(null);

  const switchTo = (r: ReaderView, d: Device) => {
    setBusy(true);
    api.switchReader(r.root, d.root)
      .then(result => { if (!result.switched) setRefused({ reader: r.name, to: d.name, result }); })
      .catch(fail)
      .finally(() => setBusy(false));
  };
  const help = (r: ReaderView, d: Device) => {
    api.helpReader(r.root, d.root)
      .then(res => { if (!res.added) setHelpRefused(`${d.name} no puede ayudar a ${r.name}: ${res.error ?? 'no se pudo.'}`); })
      .catch(fail);
  };
  const unhelp = (r: ReaderView, h: ReaderHelperView) => { api.unhelpReader(r.root, h.folder).catch(fail); };

  const dialogs: ReactNode = <>
    {helpRefused && (
      <Confirm info text="No se añadió el ayudante" detail={helpRefused} yes="Entendido"
        onYes={() => setHelpRefused(null)} onNo={() => setHelpRefused(null)} />
    )}
    {refused && (
      <Confirm info
        text="No se cambió el lector"
        detail={refused.result.missingCount > 0
          ? `En ${refused.to} faltan ${refused.result.missingCount} de los ficheros pendientes (o tienen otro tamaño). Sigue leyendo de ${refused.reader}.`
          : `${refused.result.error ?? 'No se pudo cambiar.'} Sigue leyendo de ${refused.reader}.`}
        list={refused.result.missing}
        yes="Entendido"
        onYes={() => setRefused(null)}
        onNo={() => setRefused(null)} />
    )}
  </>;

  return { busy, switchTo, help, unhelp, dialogs };
}
