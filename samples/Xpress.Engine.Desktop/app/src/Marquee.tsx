import type { MarqueeBox } from './useMarquee';

/** El rectángulo que se ve mientras se arrastra. */
export function Marquee({ box }: { box: MarqueeBox | null }) {
  if (!box) return null;
  return <div className="marquee" style={box} aria-hidden="true" />;
}
