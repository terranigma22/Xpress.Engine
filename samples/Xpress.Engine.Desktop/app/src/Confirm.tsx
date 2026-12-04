import { useEffect, useRef } from 'react';

/**
 * Confirmación dentro de la ventana. La vista web de Tauri en macOS no muestra el confirm() del
 * navegador (devuelve «no» sin enseñar nada), así que se pregunta aquí.
 */
export function Confirm({ text, detail, list, yes, info, onYes, onNo }: {
  text: string;
  detail?: string;
  /** Lista larga (p. ej. lo que se borrará), con su propia barra de desplazamiento. */
  list?: string[];
  yes: string;
  /** Solo informa: un único botón, sin color de peligro. */
  info?: boolean;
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
      <div className={`dialog${list?.length ? ' wide' : ''}`} role="alertdialog" aria-modal="true" aria-label={text}>
        <b>{text}</b>
        {detail && <p>{detail}</p>}
        {list && list.length > 0 && <ul className="flist">{list.map((l, i) => <li key={i}>{l}</li>)}</ul>}
        <div className="dbtns">
          {!info && <button className="dbtn" onClick={onNo}>Volver</button>}
          <button className={`dbtn ${info ? 'primary' : 'danger-fill'}`} ref={yesButton} onClick={onYes}>{yes}</button>
        </div>
      </div>
    </div>
  );
}
