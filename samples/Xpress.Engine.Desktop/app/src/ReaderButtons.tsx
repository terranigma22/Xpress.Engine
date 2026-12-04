import { useEffect, useRef, useState } from 'react';
import { api, formatBytes, type Device, type ReaderView, type SwitchReaderResult } from './api';
import { Confirm } from './Confirm';
import { Icon } from './icons';
import { kindIcon } from './model';

/**
 * Botones de los lectores en la barra de abajo. «Cambiar lector»: lo pendiente de un lector pasa a
 * leerse de otro disco con la misma información (el engine lo comprueba antes) y el viejo queda libre.
 * «Ayudar a lector»: otro disco con la misma información lee parte de lo pendiente; aún sin hacer.
 */
export function ReaderButtons({ reader, devices, fail }: {
  /** El lector seleccionado: sobre él actúan los botones. */
  reader?: ReaderView;
  devices: Device[];
  fail: (e: unknown) => void;
}) {
  const [open, setOpen] = useState(false);
  const [helpOpen, setHelpOpen] = useState(false);
  const [helpRefused, setHelpRefused] = useState<string | null>(null);
  const helpRoot = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!helpOpen) return;
    const close = (e: MouseEvent) => { if (!helpRoot.current?.contains(e.target as Node)) setHelpOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') setHelpOpen(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [helpOpen]);
  const [busy, setBusy] = useState(false);
  const [refused, setRefused] = useState<{ reader: string; to: string; result: SwitchReaderResult } | null>(null);
  const root = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => { if (!root.current?.contains(e.target as Node)) setOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [open]);

  const none = !reader;

  const switchTo = (r: ReaderView, d: Device) => {
    setOpen(false);
    setBusy(true);
    api.switchReader(r.root, d.root)
      .then(result => { if (!result.switched) setRefused({ reader: r.name, to: d.name, result }); })
      .catch(fail)
      .finally(() => setBusy(false));
  };

  return (
    <>
      <div className="msel" ref={root}>
        <button className="ib" disabled={none || busy} aria-haspopup="menu" aria-expanded={open} aria-label="Cambiar lector"
          data-tip={open ? undefined : none ? 'Cambiar lector (no hay ningún lector trabajando)'
            : `Cambiar lector: ${reader.name}\nLo pendiente se lee de otro disco con la misma información\ny ${reader.name} queda libre`}
          data-tip-up="" onClick={() => setOpen(!open)}>
          <Icon name="swap" size={15} />
        </button>
        {open && reader && (() => {
          const others = devices.filter(d => d.root !== reader.root);
          return (
            <div className="mmenu left" role="menu" aria-label="Cambiar lector">
              <div className="mhead">{reader.name}: leer lo pendiente desde…</div>
              {others.length === 0 && <div className="mempty">No hay otro disco conectado.</div>}
              {others.map(d => (
                <button key={d.id} role="menuitem" onClick={() => switchTo(reader, d)}>
                  <Icon name={kindIcon(d.kind)} size={14} />
                  <span><b>{d.name}</b><small>{formatBytes(d.totalBytes - d.freeBytes)} ocupados</small></span>
                </button>
              ))}
            </div>
          );
        })()}
      </div>
      <div className="msel" ref={helpRoot}>
        <button className="ib" disabled={none} aria-haspopup="menu" aria-expanded={helpOpen} aria-label="Ayudar a lector"
          data-tip={helpOpen ? undefined : none ? 'Ayudar a lector (no hay ningún lector trabajando)'
            : `Ayudar a ${reader.name}\nOtro disco con la misma información lee parte de lo pendiente\n(solo cuando hay destinos esperando)`}
          data-tip-up="" onClick={() => setHelpOpen(!helpOpen)}>
          <Icon name="help" size={15} />
        </button>
        {helpOpen && reader && (() => {
          const used = new Set([reader.root, ...reader.helpers.map(h => h.volume)]);
          const others = devices.filter(d => !used.has(d.root));
          return (
            <div className="mmenu left" role="menu" aria-label="Ayudar a lector">
              <div className="mhead">¿Quién ayuda a {reader.name}?</div>
              {others.length === 0 && <div className="mempty">No hay otro disco conectado.</div>}
              {others.map(d => (
                <button key={d.id} role="menuitem" onClick={() => {
                  setHelpOpen(false);
                  api.helpReader(reader.root, d.root)
                    .then(r => { if (!r.added) setHelpRefused(`${d.name} no puede ayudar a ${reader.name}: ${r.error ?? 'no se pudo.'}`); })
                    .catch(fail);
                }}>
                  <Icon name={kindIcon(d.kind)} size={14} />
                  <span><b>{d.name}</b><small>{formatBytes(d.totalBytes - d.freeBytes)} ocupados</small></span>
                </button>
              ))}
              {reader.helpers.length > 0 && <>
                <div className="mhead">Ayudan ahora</div>
                {reader.helpers.map(h => (
                  <button key={h.folder} role="menuitem" onClick={() => { setHelpOpen(false); api.unhelpReader(reader.root, h.folder).catch(fail); }}>
                    <Icon name="x" size={14} />
                    <span><b>Quitar {h.name}</b><small>leyó {h.filesRead} fichero{h.filesRead === 1 ? '' : 's'}</small></span>
                  </button>
                ))}
              </>}
            </div>
          );
        })()}
      </div>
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
    </>
  );
}
