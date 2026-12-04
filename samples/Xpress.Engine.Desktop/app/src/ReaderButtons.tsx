import { useEffect, useRef, useState } from 'react';
import { type Device, type ReaderView } from './api';
import { Icon } from './icons';
import { HelpChoices, SwitchChoices } from './ReaderMenus';
import { useReaderActions } from './useReaderActions';

/** Cierra un menú al pulsar fuera de «root» o con Escape. */
function useDismiss(open: boolean, root: React.RefObject<HTMLDivElement | null>, close: () => void) {
  useEffect(() => {
    if (!open) return;
    const out = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) close(); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') close(); };
    document.addEventListener('mousedown', out);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', out); document.removeEventListener('keydown', esc); };
  }, [open, root, close]);
}

/**
 * Botones de los lectores en la barra de abajo. «Cambiar lector»: lo pendiente de un lector pasa a
 * leerse de otro disco con la misma información (el engine lo comprueba antes) y el viejo queda libre.
 * «Ayudar a lector»: otro disco con la misma información lee parte de lo pendiente.
 * Los mismos menús salen en el clic derecho de la lista de lectores (ReaderMenus.tsx).
 */
export function ReaderButtons({ reader, devices, fail }: {
  /** El lector seleccionado: sobre él actúan los botones. */
  reader?: ReaderView;
  devices: Device[];
  fail: (e: unknown) => void;
}) {
  const [open, setOpen] = useState(false);
  const [helpOpen, setHelpOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const helpRoot = useRef<HTMLDivElement>(null);
  useDismiss(open, root, () => setOpen(false));
  useDismiss(helpOpen, helpRoot, () => setHelpOpen(false));
  const actions = useReaderActions(fail);

  const none = !reader;

  return (
    <>
      <div className="msel" ref={root}>
        <button className="ib" disabled={none || actions.busy} aria-haspopup="menu" aria-expanded={open} aria-label="Cambiar lector"
          data-tip={open ? undefined : none ? 'Cambiar lector (no hay ningún lector trabajando)'
            : `Cambiar lector: ${reader.name}\nLo pendiente se lee de otro disco con la misma información\ny ${reader.name} queda libre`}
          data-tip-up="" onClick={() => setOpen(!open)}>
          <Icon name="swap" size={15} />
        </button>
        {open && reader && (
          <div className="mmenu left" role="menu" aria-label="Cambiar lector">
            <SwitchChoices reader={reader} devices={devices} onPick={d => { setOpen(false); actions.switchTo(reader, d); }} />
          </div>
        )}
      </div>
      <div className="msel" ref={helpRoot}>
        <button className="ib" disabled={none} aria-haspopup="menu" aria-expanded={helpOpen} aria-label="Ayudar a lector"
          data-tip={helpOpen ? undefined : none ? 'Ayudar a lector (no hay ningún lector trabajando)'
            : `Ayudar a ${reader.name}\nOtro disco con la misma información lee parte de lo pendiente\n(solo cuando hay destinos esperando)`}
          data-tip-up="" onClick={() => setHelpOpen(!helpOpen)}>
          <Icon name="help" size={15} />
        </button>
        {helpOpen && reader && (
          <div className="mmenu left" role="menu" aria-label="Ayudar a lector">
            <HelpChoices reader={reader} devices={devices}
              onPick={d => { setHelpOpen(false); actions.help(reader, d); }}
              onUnhelp={h => { setHelpOpen(false); actions.unhelp(reader, h); }} />
          </div>
        )}
      </div>
      {actions.dialogs}
    </>
  );
}
