import { useEffect, useRef, useState } from 'react';

/**
 * Un solo tooltip flotante para toda la app: lee el `data-tip` del elemento bajo el ratón y se
 * pinta encima de todo, así ninguna celda o nombre recortado lo corta. Se queda dentro de la ventana.
 *   data-tip-up    → encima del elemento (por defecto, debajo)
 *   data-tip-right → a la derecha
 */
export function Tooltip() {
  const [tip, setTip] = useState<{ text: string; x: number; y: number; place: 'down' | 'up' | 'right' } | null>(null);
  const box = useRef<HTMLDivElement>(null);
  const [pos, setPos] = useState<{ left: number; top: number } | null>(null);

  useEffect(() => {
    let timer: number | undefined;
    let current: Element | null = null;
    const over = (e: MouseEvent) => {
      const el = (e.target as Element | null)?.closest?.('[data-tip]') ?? null;
      if (el === current) return;
      current = el;
      clearTimeout(timer);
      setTip(null);
      if (!el) return;
      timer = window.setTimeout(() => {
        const text = el.getAttribute('data-tip');
        if (!text) return;
        const r = el.getBoundingClientRect();
        const place = el.hasAttribute('data-tip-right') ? 'right' : el.hasAttribute('data-tip-up') ? 'up' : 'down';
        setTip({
          text,
          place,
          x: place === 'right' ? r.right + 8 : r.left + r.width / 2,
          y: place === 'right' ? r.top + r.height / 2 : place === 'up' ? r.top - 6 : r.bottom + 6,
        });
      }, 350);
    };
    const hide = () => { clearTimeout(timer); current = null; setTip(null); };
    document.addEventListener('mouseover', over);
    document.addEventListener('mousedown', hide);
    document.addEventListener('scroll', hide, true);
    window.addEventListener('blur', hide);
    return () => {
      clearTimeout(timer);
      document.removeEventListener('mouseover', over);
      document.removeEventListener('mousedown', hide);
      document.removeEventListener('scroll', hide, true);
      window.removeEventListener('blur', hide);
    };
  }, []);

  // Coloca el tooltip una vez medido, sin salirse de la ventana.
  useEffect(() => {
    if (!tip || !box.current) { setPos(null); return; }
    const { width: w, height: h } = box.current.getBoundingClientRect();
    const margin = 6;
    let left = tip.place === 'right' ? tip.x : tip.x - w / 2;
    let top = tip.place === 'right' ? tip.y - h / 2 : tip.place === 'up' ? tip.y - h : tip.y;
    if (tip.place === 'down' && top + h > innerHeight - margin) top = tip.y - h - 30;   // sin sitio abajo: arriba
    if (tip.place === 'up' && top < margin) top = tip.y + 30;
    left = Math.max(margin, Math.min(left, innerWidth - w - margin));
    top = Math.max(margin, Math.min(top, innerHeight - h - margin));
    setPos({ left, top });
  }, [tip]);

  if (!tip) return null;
  return (
    <div ref={box} className="tooltip" role="tooltip"
      style={{ left: pos?.left ?? -9999, top: pos?.top ?? -9999, opacity: pos ? 1 : 0 }}>
      <TipBody text={tip.text} />
    </div>
  );
}

/**
 * Un tooltip normal es texto. Si alguna línea trae `Etiqueta\tValor`, se pinta como tabla de dos
 * columnas alineadas; las líneas sin tabulador son cabeceras. Así los tooltips con muchos datos
 * (el RAM meter) se leen de un vistazo sin tocar el resto.
 */
function TipBody({ text }: { text: string }) {
  const lines = text.split('\n');
  if (!lines.some(line => line.includes('\t'))) return <>{text}</>;
  return (
    <div className="tipgrid">
      {lines.map((line, i) => {
        const tab = line.indexOf('\t');
        return tab < 0
          ? <div className="tiphead" key={i}>{line}</div>
          : <div className="tiprow" key={i}><span>{line.slice(0, tab)}</span><b>{line.slice(tab + 1)}</b></div>;
      })}
    </div>
  );
}
