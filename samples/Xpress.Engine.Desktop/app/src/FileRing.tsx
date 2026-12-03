/** Progreso de un fichero en un círculo pequeño: el del que se escribe o se lee ahora. */
export function FileRing({ percent, color = 'var(--accent)', label }: { percent: number; color?: string; label?: string }) {
  const r = 5.5;
  const c = 2 * Math.PI * r;
  const p = Math.max(0, Math.min(100, percent));
  return (
    <svg className="ring" width="14" height="14" viewBox="0 0 14 14" role="progressbar" aria-valuemin={0} aria-valuemax={100}
      aria-valuenow={Math.round(p)} aria-label={label}>
      <circle cx="7" cy="7" r={r} fill="none" stroke="var(--line-2)" strokeWidth="2" />
      <circle cx="7" cy="7" r={r} fill="none" stroke={color} strokeWidth="2" strokeLinecap="round"
        strokeDasharray={c} strokeDashoffset={c * (1 - p / 100)} transform="rotate(-90 7 7)" />
    </svg>
  );
}

/** Progreso del fichero que se escribe ahora en un destino: círculo y porcentaje; el nombre, en el tooltip. */
export function NowFiles({ files, color }: { files: { name: string; percent: number }[]; color?: string }) {
  return (
    <>
      {files.map(f => (
        <span className="nowfile" key={f.name} data-tip={`${f.name} · ${Math.floor(f.percent)}%`}>
          <FileRing percent={f.percent} color={color} label={f.name} />
          <span className="fpct">{Math.floor(f.percent)}%</span>
        </span>
      ))}
    </>
  );
}
