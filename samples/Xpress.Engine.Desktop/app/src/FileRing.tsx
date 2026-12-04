/** Progreso de un fichero en un círculo pequeño: el del que se escribe o se lee ahora. */
export function FileRing({ percent, color = 'var(--accent)', label }: { percent: number; color?: string; label?: string }) {
  // Relleno, como una tarta: un trazo tan ancho como el radio pinta el sector.
  const r = 3;
  const c = 2 * Math.PI * r;
  const p = Math.max(0, Math.min(100, percent));
  return (
    <svg className="ring" width="14" height="14" viewBox="0 0 14 14" role="progressbar" aria-valuemin={0} aria-valuemax={100}
      aria-valuenow={Math.round(p)} aria-label={label}>
      <circle cx="7" cy="7" r="6.5" style={{ fill: 'color-mix(in srgb, var(--ink) 10%, transparent)' }} stroke={color} strokeOpacity=".45" strokeWidth="1" />
      <circle cx="7" cy="7" r={r} fill="none" stroke={color} strokeWidth={2 * r}
        strokeDasharray={c} strokeDashoffset={c * (1 - p / 100)} transform="rotate(-90 7 7)" />
    </svg>
  );
}

/**
 * El fichero que se escribe (o se lee) ahora: un solo círculo (el nombre y el %, en el tooltip) y,
 * delante, cuántos ficheros ya leídos esperan su turno. Siempre ocupa el mismo hueco, haya círculo
 * o no: así la barra de al lado nunca cambia de tamaño.
 */
export function NowFile({ current, queued = 0, color }: {
  current?: { name: string; percent: number } | null;
  queued?: number;
  color?: string;
}) {
  return (
    <span className="nowslot">
      {current && queued > 0 && <span className="queued" data-tip={`${queued} ${queued === 1 ? 'fichero leído espera' : 'ficheros leídos esperan'} su turno`}>+{queued}</span>}
      {current && <span className="nowfile" data-tip={`${current.name} · ${Math.floor(current.percent)}%`}>
        <FileRing percent={current.percent} color={color} label={current.name} />
      </span>}
    </span>
  );
}

/**
 * La RAM de un destino: un aro que se llena con lo leído que espera a escribirse en él. Lleno quiere
 * decir que el lector ya no le puede dar más hasta que escriba (el destino es el lento).
 */
export function RamRing({ used, limit }: { used: number; limit: number }) {
  // Relleno, como el del fichero actual; el color dice cuánto le queda: verde, ámbar, rojo (lleno).
  const p = limit > 0 ? Math.max(0, Math.min(100, (100 * used) / limit)) : 0;
  const color = p >= 95 ? 'var(--bad)' : p >= 70 ? 'var(--warn)' : 'var(--ok)';
  return <FileRing percent={p} color={color} label="RAM del destino" />;
}
