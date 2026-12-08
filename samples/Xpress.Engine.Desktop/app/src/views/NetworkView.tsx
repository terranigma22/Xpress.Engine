import { useEffect, useState } from 'react';
import { api, formatBytes, type Device, type LiveStatus, type NetworkIncoming, type NetworkStatus } from '../api';
import { Icon } from '../icons';
import { qrPath } from '../qr';
import { deviceDescription, isRemote, kindIcon } from '../model';

const peerOf = (d: Device) => d.id.slice('agent:'.length).split('|')[0];

/** La página «Red»: este equipo, los que hay en la red, emparejar y los discos de cada emparejado. */
export function NetworkView({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  return (
    <>
      <NetworkPeers devices={devices.filter(isRemote)} fail={fail} />
    </>
  );
}

/** «Copiando a Datos: foto.jpg 45 % · 12 ficheros, 1,2 GB», o lo que acaba de llegar. */
function incomingText(i: NetworkIncoming) {
  const total = `${i.files} ${i.files === 1 ? 'fichero' : 'ficheros'}, ${formatBytes(i.bytes)}`;
  if (!i.active) return `Copió a ${i.deviceName}: ${total}`;
  const name = i.file?.split('/').pop();
  const pct = i.fileLength > 0 ? ` ${Math.floor((i.fileBytes / i.fileLength) * 100)} %` : '';
  return `Copiando a ${i.deviceName}${name ? `: ${name}${pct}` : ''} · ${total}`;
}

// La IP que el otro equipo tiene más a mano: la de casa o la oficina (192.168, 10, 172.16-31) antes que
// las demás, y la que el sistema se pone solo cuando no hay red (169.254) al final.
const ipRank = (ip: string) => ip.startsWith('192.168.') ? 0 : ip.startsWith('10.') ? 1
  : /^172\.(1[6-9]|2\d|3[01])\./.test(ip) ? 2 : ip.startsWith('169.254.') ? 4 : 3;

/**
 * «Este equipo»: una fila por red con sus dos direcciones. La de la app, para escribirla en otro equipo
 * si no lo encuentra solo; la de la página en vivo, de solo lectura, para que los clientes vean desde el
 * móvil cómo va su copia (abrirla la enciende si estaba apagada).
 */
function SelfTable({ self, fail }: { self: NonNullable<NetworkStatus['self']>; fail: (e: unknown) => void }) {
  const [live, setLive] = useState<LiveStatus | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [qr, setQr] = useState<string | null>(null);

  useEffect(() => {
    let alive = true;
    const load = () => api.live().then(l => { if (alive) setLive(l); }).catch(() => { /* el servidor ya avisa en el registro */ });
    load();
    // Las IP cambian si el equipo cambia de wifi.
    const timer = window.setInterval(load, 5000);
    return () => { alive = false; window.clearInterval(timer); };
  }, []);

  const addresses = [...self.addresses].sort((a, b) => ipRank(a) - ipRank(b));
  const port = self.port !== 5200 ? `:${self.port}` : '';
  const showLive = !!live?.available;
  const copy = (text: string) => navigator.clipboard.writeText(text)
    .then(() => { setCopied(text); window.setTimeout(() => setCopied(c => (c === text ? null : c)), 1500); })
    .catch(fail);
  const open = (address: string) => {
    if (busy) return;
    setBusy(true);
    api.openLive(address).then(setLive).catch(fail).finally(() => setBusy(false));
  };
  const copyButton = (text: string) => (
    <button className="ib" aria-label={`Copiar ${text}`} data-tip={copied === text ? 'Copiada' : 'Copiar'} onClick={() => copy(text)}>
      <Icon name={copied === text ? 'check' : 'files'} size={13} />
    </button>
  );
  // Cómo está la página en vivo: un punto en la cabecera de su columna, con el detalle en el tooltip.
  const liveDot = !live?.available ? null
    : live.running ? <span className="netdot ok" role="img" aria-label="Encendida" data-tip={`Encendida en el puerto ${live.port}. Si un móvil no la abre, el cortafuegos tiene que dejar pasar ese puerto.`}>●</span>
      : live.enabled && live.error ? <span className="netdot bad" role="img" aria-label="No se pudo abrir" data-tip={live.error}>●</span>
        : <span className="netdot mute" role="img" aria-label="Apagada" data-tip="Apagada. «Abrir» la enciende.">●</span>;

  return (
    <section className="netsec">
      <div className="sechead">
        <h3>Este equipo <span className="mute">· {self.name}</span></h3>
      </div>
      {addresses.length === 0
        ? <p className="mute">Sin red: conecta este equipo a la wifi o al cable.</p>
        : (
          <table className="devtable addrtable">
            <thead>
              <tr>
                <th data-tip="Escríbela en el otro equipo si no encuentra este solo">Dirección</th>
                {showLive && <th><span data-tip="Solo lectura: tus clientes ven desde el móvil cómo va su copia">Página en vivo</span> {liveDot}</th>}
              </tr>
            </thead>
            <tbody>
              {addresses.map(ip => {
                const url = live ? `http://${ip}:${live.port}/` : '';
                return (
                  <tr key={ip} className="static">
                    <td><span className="addr"><span className="ip">{ip}{port}</span>{copyButton(`${ip}${port}`)}</span></td>
                    {showLive && (
                      <td>
                        <span className="addr">
                          <span className="ip">{url}</span>
                          {copyButton(url)}
                          <button className="ib" aria-label={`Código QR de ${url}`} data-tip="Código QR para abrirla con el móvil" onClick={() => setQr(url)}>
                            <Icon name="qr" size={13} />
                          </button>
                          <button className="ib" disabled={busy} aria-label={`Abrir ${url}`} data-tip="Abrir" onClick={() => open(ip)}>
                            <Icon name="external" size={13} />
                          </button>
                        </span>
                      </td>
                    )}
                  </tr>
                );
              })}
            </tbody>
          </table>
        )}
      {qr && <QrDialog url={qr} on={!!live?.running} onClose={() => setQr(null)} />}
    </section>
  );
}

/** El QR de la página en vivo, para que un cliente la abra apuntando con la cámara del móvil. */
function QrDialog({ url, on, onClose }: { url: string; on: boolean; onClose: () => void }) {
  const { path, size } = qrPath(url);
  useEffect(() => {
    const keys = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.stopImmediatePropagation(); onClose(); } };
    window.addEventListener('keydown', keys, true);
    return () => window.removeEventListener('keydown', keys, true);
  }, [onClose]);
  return (
    <div className="modal" role="presentation" onMouseDown={e => e.target === e.currentTarget && onClose()}>
      <div className="dialog qrdialog" role="dialog" aria-modal="true" aria-label="Código QR de la página en vivo">
        <svg viewBox={`-4 -4 ${size + 8} ${size + 8}`} role="img" aria-label={`Código QR de ${url}`} shapeRendering="crispEdges">
          <rect x={-4} y={-4} width={size + 8} height={size + 8} fill="#fff" />
          <path d={path} fill="#000" />
        </svg>
        <span className="ip">{url}</span>
        {!on && <small className="mute">La página está apagada: «Abrir» la enciende.</small>}
        <div className="dbtns"><button className="dbtn primary" autoFocus onClick={onClose}>Cerrar</button></div>
      </div>
    </div>
  );
}

/**
 * La app en otros equipos de la red, con el aspecto de «Dispositivos»: una fila por equipo y, debajo,
 * una tabla con los discos de cada emparejado y sus casillas. Se ven solos si están en la misma red
 * (o se añaden por su IP); para ver sus discos, se empareja con el código que enseña su pantalla.
 * Lo que otro equipo copia a los discos de este se ve en su fila mientras llega.
 */
function NetworkPeers({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  const [net, setNet] = useState<NetworkStatus | null>(null);
  const [address, setAddress] = useState('');
  const [pairing, setPairing] = useState<{ address: string; port: number; name: string } | null>(null);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [now, setNow] = useState(() => Date.now());
  // Lo marcado se ve al instante, sin esperar a la siguiente lectura de dispositivos.
  const [pending, setPending] = useState<Record<string, boolean>>({});
  const [pendingDelete, setPendingDelete] = useState<Record<string, boolean>>({});

  useEffect(() => {
    let alive = true;
    const load = () => api.network().then(n => { if (alive) setNet(n); }).catch(() => { /* el servidor ya avisa en el registro */ });
    load();
    const timer = window.setInterval(() => { load(); setNow(Date.now()); }, 1000);
    return () => { alive = false; window.clearInterval(timer); };
  }, []);

  if (!net) return null;
  if (!net.enabled) {
    return (
      <div className="page wide">
        <h2>Red</h2>
        <p className="mute">La red está apagada en este equipo (el puerto 5200 está ocupado o se arrancó sin red).</p>
      </div>
    );
  }

  const run = (work: () => Promise<NetworkStatus>, done?: () => void) => {
    if (busy) return;
    setBusy(true);
    work().then(n => { setNet(n); done?.(); }).catch(fail).finally(() => setBusy(false));
  };
  const visible = (d: Device) => pending[d.id] ?? d.visible;
  const setVisible = (list: Device[], value: boolean) => {
    setPending(p => ({ ...p, ...Object.fromEntries(list.map(d => [d.id, value])) }));
    api.setDevicesVisible(list.map(d => d.id), value).catch(e => {
      setPending(p => { const next = { ...p }; list.forEach(d => delete next[d.id]); return next; });
      fail(e);
    });
  };
  const canDelete = (d: Device) => pendingDelete[d.id] ?? d.canDelete;
  const setCanDelete = (list: Device[], value: boolean) => {
    setPendingDelete(p => ({ ...p, ...Object.fromEntries(list.map(d => [d.id, value])) }));
    api.setDevicesCanDelete(list.map(d => d.id), value).catch(e => {
      setPendingDelete(p => { const next = { ...p }; list.forEach(d => delete next[d.id]); return next; });
      fail(e);
    });
  };
  const left = net.code ? Math.max(0, Math.round((Date.parse(net.code.expires) - now) / 1000)) : 0;

  return (
    <div className="page wide">
      <h2>Red</h2>

      {net.self && <SelfTable self={net.self} fail={fail} />}

      <section className="netsec">
      <div className="sechead">
        <h3>Otros equipos</h3>
        {net.code && left > 0 ? (
          <span className="paircode" aria-live="polite"
            data-tip={`Escríbelo en el otro equipo. Caduca en ${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')}`}>
            Código <b>{net.code.code}</b>
          </span>
        ) : (
          <button className="ib" disabled={busy} onClick={() => run(api.networkCode)} aria-label="Mostrar código para emparejar"
            data-tip="Mostrar código para emparejar: otro equipo lo escribe para emparejarse con este (vale 5 minutos y una vez)" data-tip-end="">
            <Icon name="net" size={14} />
          </button>
        )}
        <form className="netadd inline" onSubmit={e => { e.preventDefault(); const a = address.trim(); if (a) run(() => api.networkProbe(a), () => setAddress('')); }}>
          <input className="txtin" value={address} onChange={e => setAddress(e.target.value)} disabled={busy}
            autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} placeholder="IP del otro equipo" aria-label="IP del otro equipo" />
          <button type="submit" className="ib" disabled={!address.trim() || busy} aria-label="Buscar por IP"
            data-tip="Buscar por IP: si el otro equipo no sale solo (hay redes que no dejan anunciarse)" data-tip-end="">
            <Icon name="search" size={14} />
          </button>
        </form>
      </div>
      <table className="devtable">
        <colgroup><col /><col className="c-action" /></colgroup>
        <thead><tr><th>Equipo</th><th /></tr></thead>
        <tbody>
          {net.peers.map(p => (
            <tr key={p.id} className={`static${p.online ? '' : ' off'}`} title={`${p.address}:${p.port}`}>
              <td>
                <div className="devname">
                  <Icon name="net" size={20} />
                  <div>
                    <b><span className={`netdot ${p.online ? 'ok' : p.checkedUtc ? 'bad' : 'mute'}`} role="img"
                      aria-label={p.online ? 'Emparejado' : p.checkedUtc ? 'No responde' : 'Conectando'}
                      data-tip={p.online ? 'Emparejado y conectado' : p.checkedUtc ? (p.error ?? 'No responde') : 'Conectando…'}>● </span>{p.name}</b>
                    <small>
                      {p.address} · {p.online ? `${p.devices} ${p.devices === 1 ? 'disco' : 'discos'}` : p.checkedUtc ? (p.error ?? 'No responde') : 'Conectando…'}
                    </small>
                    {p.incoming.map(i => (
                      <small key={i.device} className={i.active ? 'acc' : ''} aria-live="polite">
                        {i.active && <Icon name="net" size={11} />} {incomingText(i)}
                      </small>
                    ))}
                  </div>
                </div>
              </td>
              <td className="r">
                <button className="ib" disabled={busy} aria-label={`Quitar ${p.name}`} data-tip="Quitar: deja de estar emparejado (en los dos equipos)" data-tip-end=""
                  onClick={() => run(() => api.networkUnpair(p.id))}><Icon name="x" size={13} /></button>
              </td>
            </tr>
          ))}
          {net.found.map(f => (
            <tr key={f.id} className="static off" title={`${f.address}:${f.port}`}>
              <td>
                <div className="devname">
                  <Icon name="net" size={20} />
                  <div>
                    <b>{f.name}</b>
                    <small>{f.address} · sin emparejar</small>
                  </div>
                </div>
              </td>
              <td className="r">
                <button className="ib" disabled={busy} aria-label={`Emparejar con ${f.name}`} data-tip="Emparejar con el código que enseña ese equipo" data-tip-end=""
                  onClick={() => { setPairing({ address: f.address, port: f.port, name: f.name }); setCode(''); }}>
                  <Icon name="net" size={13} />
                </button>
              </td>
            </tr>
          ))}
          {net.peers.length === 0 && net.found.length === 0 && (
            <tr className="static"><td colSpan={2}><span className="mute">Ningún equipo a la vista. Abre la app en el otro, o búscalo por su IP.</span></td></tr>
          )}
        </tbody>
      </table>

      {pairing && (
        <form className="netadd" onSubmit={e => { e.preventDefault(); run(() => api.networkPair(pairing.address, pairing.port, code), () => { setPairing(null); setCode(''); }); }}>
          <span>Código que enseña <b>{pairing.name}</b>:</span>
          <input className="txtin" value={code} onChange={e => setCode(e.target.value.toUpperCase())} disabled={busy} autoFocus
            autoCorrect="off" autoCapitalize="characters" autoComplete="off" spellCheck={false} placeholder="ABCD-EFGH" aria-label="Código de emparejamiento" />
          <button type="submit" className="chip" disabled={busy || code.replace(/[-\s]/g, '').length < 8}>Emparejar</button>
          <button type="button" className="chip" onClick={() => { setPairing(null); setCode(''); }}>Cancelar</button>
        </form>
      )}

      </section>

      {net.peers.map(p => {
        const disks = devices.filter(d => peerOf(d) === p.id.replaceAll('-', ''));
        if (disks.length === 0) return null;
        const shown = disks.filter(visible).length;
        const all = shown === disks.length;
        const deletable = disks.filter(canDelete).length;
        const allDelete = deletable === disks.length;
        return (
          <section key={p.id} className="netsec">
            <div className="sechead"><h3>Discos de {p.name}</h3></div>
            <table className="devtable">
              <colgroup><col /><col className="c-space" /><col className="c-check" /><col className="c-check" /></colgroup>
              <thead>
                <tr>
                  <th>Dispositivo</th>
                  <th className="r">Espacio</th>
                  <th className="c vis" data-tip={all ? 'Ocultar todos' : 'Mostrar todos'}>
                    <span>Visible</span>
                    <input type="checkbox" className="bigchk" checked={all} ref={el => { if (el) el.indeterminate = shown > 0 && !all; }}
                      aria-label={all ? `Ocultar todos los de ${p.name}` : `Mostrar todos los de ${p.name}`} onChange={() => setVisible(disks, !all)} />
                  </th>
                  <th className="c vis" data-tip={allDelete ? 'No dejar eliminar en ninguno' : 'Dejar eliminar en todos'} data-tip-end="">
                    <span>Eliminar</span>
                    <input type="checkbox" className="bigchk" checked={allDelete} ref={el => { if (el) el.indeterminate = deletable > 0 && !allDelete; }}
                      aria-label={allDelete ? `No dejar eliminar en ninguno de ${p.name}` : `Dejar eliminar en todos los de ${p.name}`} onChange={() => setCanDelete(disks, !allDelete)} />
                  </th>
                </tr>
              </thead>
              <tbody>
                {disks.map(d => {
                  const used = d.totalBytes > 0 ? (d.totalBytes - d.freeBytes) / d.totalBytes : 0;
                  return (
                    <tr key={d.id} className={visible(d) ? '' : 'off'} title={d.model ?? undefined} onClick={() => setVisible([d], !visible(d))}>
                      <td>
                        <div className="devname">
                          <Icon name={kindIcon(d.kind)} size={20} />
                          <div>
                            <b>{d.name.replace(` · ${p.name}`, '')}</b>
                            <small>{deviceDescription(d)}</small>
                          </div>
                        </div>
                      </td>
                      <td className="r">
                        <span className="usage" aria-hidden="true"><span style={{ width: `${Math.round(used * 100)}%` }} /></span>
                        <small>{formatBytes(d.freeBytes)} libres de {formatBytes(d.totalBytes)}</small>
                      </td>
                      <td className="c">
                        <input type="checkbox" className="bigchk" checked={visible(d)} aria-label={`${d.name} visible`}
                          onClick={e => e.stopPropagation()} onChange={() => setVisible([d], !visible(d))} />
                      </td>
                      <td className="c" onClick={e => { e.stopPropagation(); setCanDelete([d], !canDelete(d)); }}>
                        <input type="checkbox" className="bigchk" checked={canDelete(d)} aria-label={`Eliminar en ${d.name} desde el explorador`}
                          onClick={e => e.stopPropagation()} onChange={() => setCanDelete([d], !canDelete(d))} />
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </section>
        );
      })}
    </div>
  );
}
