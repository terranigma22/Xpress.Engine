import { useEffect, useRef } from 'react';

/**
 * Confirmación dentro de la ventana. La vista web de Tauri en macOS no muestra el confirm() del
 * navegador (devuelve «no» sin enseñar nada), así que se pregunta aquí.
 */
export function Confirm({ text, detail, yes, onYes, onNo }: {
  text: string;
  detail?: string;
  yes: string;
  onYes: () => void;
  onNo: () => void;
}) {
  const yesButton = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    yesButton.current?.focus();
    const keys = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopImmediatePropagation(); onNo(); } };
    window.addEventListener('keydown', keys, true);
    return () => window.removeEventListener('keydown', keys, true);
  }, [onNo]);

  return (
    <div className="modal" role="presentation" onMouseDown={e => e.target === e.currentTarget && onNo()}>
      <div className="dialog" role="alertdialog" aria-modal="true" aria-label={text}>
        <b>{text}</b>
        {detail && <p>{detail}</p>}
        <div className="dbtns">
          <button className="dbtn" onClick={onNo}>Volver</button>
          <button className="dbtn danger-fill" ref={yesButton} onClick={onYes}>{yes}</button>
        </div>
      </div>
    </div>
  );
}
