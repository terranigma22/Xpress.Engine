import { useCallback, useEffect, useRef, useState } from 'react';

/** El rectángulo de selección, en coordenadas del contenido de la lista (se mueve con el scroll). */
export interface MarqueeBox { left: number; top: number; width: number; height: number }

/** Lo que no empieza un rectángulo: controles y menús, que tienen su propio clic. */
const IGNORE = 'input, textarea, select, button, a, [role="menu"], .menu';
/** Lo que hay que mover el ratón antes de que sea arrastrar y no un clic. */
const THRESHOLD = 5;
/** A esta distancia del borde, la lista se desplaza sola para seguir seleccionando. */
const EDGE = 28;

/**
 * Seleccionar arrastrando, como en el Finder o el Explorador: se pulsa en cualquier sitio de la
 * lista (también sobre una fila) y se arrastra un rectángulo; queda seleccionado todo lo que toca.
 * Con ⌘/Ctrl o Mayús se suma a lo que ya había. Si el ratón casi no se mueve, es un clic normal.
 * La lista se desplaza sola al llegar arriba o abajo.
 */
export function useMarquee<K>({ container, selector, keyOf, current, onSelect }: {
  container: React.RefObject<HTMLElement | null>;
  /** Los elementos seleccionables dentro de la lista. */
  selector: string;
  keyOf: (el: Element) => K | null;
  current: () => K[];
  onSelect: (keys: K[]) => void;
}) {
  const [box, setBox] = useState<MarqueeBox | null>(null);
  const latest = useRef({ selector, keyOf, current, onSelect });
  useEffect(() => { latest.current = { selector, keyOf, current, onSelect }; });
  const stop = useRef<(() => void) | null>(null);
  useEffect(() => () => stop.current?.(), []);

  const onMouseDown = useCallback((e: React.MouseEvent) => {
    const list = container.current;
    if (!list || e.button !== 0 || (e.target as Element).closest(IGNORE)) return;
    // La barra de desplazamiento también recibe el clic: ahí no se selecciona.
    const frame = list.getBoundingClientRect();
    if (e.clientX - frame.left > list.clientWidth || e.clientY - frame.top > list.clientHeight) return;

    const additive = e.metaKey || e.ctrlKey || e.shiftKey;
    const base = additive ? latest.current.current() : [];
    const toContent = (x: number, y: number) => {
      const r = list.getBoundingClientRect();
      return { x: x - r.left + list.scrollLeft, y: y - r.top + list.scrollTop };
    };
    const start = toContent(e.clientX, e.clientY);
    let mouse = { x: e.clientX, y: e.clientY };
    let dragging = false;
    let frameId = 0;

    const update = () => {
      const end = toContent(mouse.x, mouse.y);
      const rect = {
        left: Math.min(start.x, end.x), top: Math.min(start.y, end.y),
        width: Math.abs(end.x - start.x), height: Math.abs(end.y - start.y),
      };
      setBox(rect);
      const r = list.getBoundingClientRect();
      const hits: K[] = [];
      list.querySelectorAll(latest.current.selector).forEach(el => {
        const b = el.getBoundingClientRect();
        const top = b.top - r.top + list.scrollTop;
        const left = b.left - r.left + list.scrollLeft;
        if (left < rect.left + rect.width && left + b.width > rect.left && top < rect.top + rect.height && top + b.height > rect.top) {
          const key = latest.current.keyOf(el);
          if (key != null) hits.push(key);
        }
      });
      latest.current.onSelect(additive ? [...base, ...hits.filter(k => !base.includes(k))] : hits);
    };

    // Cerca del borde, la lista se desplaza sola mientras se arrastra.
    const scrollLoop = () => {
      const r = list.getBoundingClientRect();
      const dy = mouse.y < r.top + EDGE ? -14 : mouse.y > r.bottom - EDGE ? 14 : 0;
      if (dy) { list.scrollTop += dy; update(); }
      frameId = requestAnimationFrame(scrollLoop);
    };

    const move = (ev: MouseEvent) => {
      mouse = { x: ev.clientX, y: ev.clientY };
      if (!dragging) {
        if (Math.hypot(ev.clientX - e.clientX, ev.clientY - e.clientY) < THRESHOLD) return;
        dragging = true;
        frameId = requestAnimationFrame(scrollLoop);
      }
      update();
    };
    const end = () => {
      cleanup();
      if (!dragging) return;
      // El clic que llega justo después del arrastre no debe cambiar la selección.
      const swallow = (ev: MouseEvent) => { ev.stopPropagation(); ev.preventDefault(); };
      window.addEventListener('click', swallow, { capture: true, once: true });
      setTimeout(() => window.removeEventListener('click', swallow, { capture: true }), 0);
    };
    const cleanup = () => {
      window.removeEventListener('mousemove', move);
      window.removeEventListener('mouseup', end);
      cancelAnimationFrame(frameId);
      setBox(null);
      stop.current = null;
    };
    stop.current = cleanup;
    window.addEventListener('mousemove', move);
    window.addEventListener('mouseup', end);
  }, [container]);

  return { box, onMouseDown };
}
