import { useEffect, useState } from 'react';
import { api, formatBytes, type Device, type LiveStatus, type NetworkIncoming, type NetworkStatus } from '../api';
import { Icon } from '../icons';
import { deviceDescription, isRemote, kindIcon } from '../model';

const peerOf = (d: Device) => d.id.slice('agent:'.length).split('|')[0];

/** La página «Red»: este equipo, los que hay en la red, emparejar y los discos de cada emparejado. */
export function NetworkView({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  return (
    <>
      <NetworkPeers devices={devices.filter(isRemote)} fail={fail} />
      <LiveShare fail={fail} />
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
 * «Pantalla para clientes»: una web de solo lectura con cómo va la copia de cada dispositivo, para
 * que los clientes la miren desde el móvil en la misma wifi. Apagada de fábrica; sin nombres de
 * ficheros salvo que se pida. Ni rutas, ni botones: nadie puede pausar, cancelar ni borrar desde ella.
 */
function LiveShare({ fail }: { fail: (e: unknown) => void }) {
  const [live, setLive] = useState<LiveStatus | null>(null);
  const [busy, setBusy] = useState(false);
  const [copied, setCopied] = useState<string | null>(null);

  useEffect(() => {
    let alive = true;
    const load = () => api.live().then(l => { if (alive) setLive(l); }).catch(() => { /* el servidor ya avisa en el registro */ });
    load();
    // Las IP cambian si el equipo cambia de wifi.
    const timer = window.setInterval(load, 5000);
    return () => { alive = false; window.clearInterval(timer); };
  }, []);

  if (!live?.available) return null;
  const save = (change: { enabled?: boolean; showFiles?: boolean }) => {
    if (busy) return;
    setBusy(true);
    api.setLive(change).then(setLive).catch(fail).finally(() => setBusy(false));
  };
  const open = () => {
    if (busy) return;
    setBusy(true);
    api.openLive().then(setLive).catch(fail).finally(() => setBusy(false));
  };
  const urls = [...live.addresses].sort((a, b) => ipRank(a) - ipRank(b)).map(ip => `http://${ip}:${live.port}/`);
  const copy = (text: string) => navigator.clipboard.writeText(text)
    .then(() => { setCopied(text); window.setTimeout(() => setCopied(c => (c === text ? null : c)), 1500); })
    .catch(fail);

  return (
    <div className="page wide">
      <div className="livehead">
        <h2 className="sp">Pantalla para clientes</h2>
        <button className="dbtn primary" disabled={busy} onClick={open}
          data-tip={live.enabled ? 'Ver la página tal como la ven tus clientes' : 'La enciende y la abre en el navegador'}>
          <Icon name="external" size={14} />Abrir la página
        </button>
      </div>
      <p className="mute">
        Una página de solo lectura con cómo va la copia de cada dispositivo: nombre, porcentaje, ficheros, velocidad y tiempo restante.
        Quien esté en la misma wifi la abre en el móvil con la dirección de abajo. Nadie puede pausar, cancelar ni borrar desde ella,
        y no enseña las carpetas de este equipo.
      </p>
      <div className="devlist">
        <label className="dev">
          <Icon name="net" size={16} />
          <div className="dinfo">
            <span>Mostrar el estado en la red</span>
            <small>{live.enabled ? (live.running ? `Encendida en el puerto ${live.port}` : live.error ?? 'Abriendo…') : 'Apagada: nadie la ve'}</small>
          </div>
          <button className="switch" role="switch" aria-checked={live.enabled} aria-label="Mostrar el estado de la copia en la red" disabled={busy}
            onClick={e => { e.preventDefault(); save({ enabled: !live.enabled }); }} />
        </label>
        <label className="dev">
          <Icon name="files" size={16} />
          <div className="dinfo">
            <span>Enseñar el nombre del fichero que se copia</span>
            <small>{live.showFiles ? 'Sí: se ve el fichero de cada momento' : 'No: solo el dispositivo y cómo va'}</small>
          </div>
          <button className="switch" role="switch" aria-checked={live.showFiles} aria-label="Enseñar el nombre del fichero que se copia" disabled={busy}
            onClick={e => { e.preventDefault(); save({ showFiles: !live.showFiles }); }} />
        </label>
      </div>
      {live.running && (
        urls.length === 0
          ? <p className="mute note">Sin red: conecta este equipo a la wifi para que los clientes puedan abrirla.</p>
          : (
            <div className="liveurl">
              {urls.map((url, i) => (
                <div key={url} className={`selfip${i > 0 ? ' more' : ''}`}>
                  <span className="ip">{url}</span>
                  <button className="chip" aria-label={`Copiar ${url}`} onClick={() => copy(url)}>
                    <Icon name={copied === url ? 'check' : 'files'} size={12} />{copied === url ? 'Copiada' : 'Copiar'}
                  </button>
                </div>
              ))}
              <small className="mute">Compártela con tus clientes, por ejemplo por mensaje. Si no abre, el cortafuegos tiene que dejar pasar el puerto {live.port}.</small>
            </div>
          )
      )}
    </div>
  );
}

/** «Este equipo»: su nombre y sus IP a la vista, con Copiar, para escribirlas en el otro equipo. */
function SelfRow({ self, fail }: { self: NonNullable<NetworkStatus['self']>; fail: (e: unknown) => void }) {
  const [copied, setCopied] = useState<string | null>(null);
  const addresses = [...self.addresses].sort((a, b) => ipRank(a) - ipRank(b));
  const port = self.port !== 5200 ? `:${self.port}` : '';
  const copy = (text: string) => navigator.clipboard.writeText(text)
    .then(() => { setCopied(text); window.setTimeout(() => setCopied(c => (c === text ? null : c)), 1500); })
    .catch(fail);
  return (
    <tr className="static self">
      <td colSpan={2}>
        <div className="devname">
          <Icon name="computer" size={20} />
          <div>
            <b>Este equipo · {self.name}</b>
            {addresses.length === 0
              ? <small className="mute">Sin red: conecta este equipo a la wifi o al cable.</small>
              : addresses.map((ip, i) => (
                <div key={ip} className={`selfip${i > 0 ? ' more' : ''}`}>
                  <span className="ip">{ip}{port}</span>
                  <button className="chip" aria-label={`Copiar ${ip}${port}`} onClick={() => copy(`${ip}${port}`)}>
                    <Icon name={copied === `${ip}${port}` ? 'check' : 'files'} size={12} />{copied === `${ip}${port}` ? 'Copiada' : 'Copiar'}
                  </button>
                </div>
              ))}
            {addresses.length > 0 && <small className="mute">Si el otro equipo no lo encuentra solo, escribe allí esta IP.</small>}
          </div>
        </div>
      </td>
    </tr>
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
      <p className="mute">
        Otros equipos con esta app en la misma red. Empareja una vez con el código que enseña el otro equipo: sus discos visibles
        salen aquí y en Destinos, y la copia va por la red. Lo que otro equipo copie a los discos de este se ve en su fila.
      </p>

      <table className="devtable">
        <colgroup><col /><col className="c-action" /></colgroup>
        <thead><tr><th>Equipo</th><th /></tr></thead>
        <tbody>
          {net.self && <SelfRow self={net.self} fail={fail} />}
          {net.peers.map(p => (
            <tr key={p.id} className={`static${p.online ? '' : ' off'}`} title={`${p.address}:${p.port}`}>
              <td>
                <div className="devname">
                  <Icon name="net" size={20} />
                  <div>
                    <b><span className={`netdot ${p.online ? 'ok' : p.checkedUtc ? 'bad' : 'mute'}`} aria-hidden="true">● </span>{p.name}</b>
                    <small>
                      {p.address} · {p.online ? `Emparejado · ${p.devices} ${p.devices === 1 ? 'disco' : 'discos'}` : p.checkedUtc ? (p.error ?? 'No responde') : 'Conectando…'}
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
                <button className="chip" disabled={busy} aria-label={`Quitar ${p.name}`} data-tip="Deja de estar emparejado (en los dos equipos)." data-tip-end=""
                  onClick={() => run(() => api.networkUnpair(p.id))}><Icon name="x" size={12} />Quitar</button>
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
                    <small>{f.address} · {f.manual ? 'Añadido por IP' : 'En la red'} · sin emparejar</small>
                  </div>
                </div>
              </td>
              <td className="r">
                <button className="chip" disabled={busy} onClick={() => { setPairing({ address: f.address, port: f.port, name: f.name }); setCode(''); }}>
                  <Icon name="net" size={12} />Emparejar…
                </button>
              </td>
            </tr>
          ))}
          {net.peers.length === 0 && net.found.length === 0 && (
            <tr className="static"><td colSpan={2}><span className="mute">Aún no se ve ningún equipo. Abre la app en el otro equipo, o búscalo por su IP.</span></td></tr>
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

      <div className="netadd">
        {net.code && left > 0 ? (
          <span className="paircode" aria-live="polite">
            Código: <b>{net.code.code}</b> <span className="mute">· escríbelo en el otro equipo · caduca en {Math.floor(left / 60)}:{String(left % 60).padStart(2, '0')}</span>
          </span>
        ) : (
          <button className="chip" disabled={busy} onClick={() => run(api.networkCode)}
            data-tip="Enseña un código de 8 letras para que otro equipo se empareje con este. Vale 5 minutos y una sola vez.">
            <Icon name="net" size={14} />Mostrar código para emparejar
          </button>
        )}
        <form className="netadd inline" onSubmit={e => { e.preventDefault(); const a = address.trim(); if (a) run(() => api.networkProbe(a), () => setAddress('')); }}>
          <input className="txtin" value={address} onChange={e => setAddress(e.target.value)} disabled={busy}
            autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} placeholder="192.168.1.20" aria-label="IP del otro equipo" />
          <button type="submit" className="chip" disabled={!address.trim() || busy}
            data-tip="Si el otro equipo no sale solo (hay redes que no dejan anunciarse), búscalo por su IP.">
            <Icon name="search" size={14} />Buscar por IP
          </button>
        </form>
      </div>

      {net.peers.map(p => {
        const disks = devices.filter(d => peerOf(d) === p.id.replaceAll('-', ''));
        if (disks.length === 0) return null;
        const shown = disks.filter(visible).length;
        const all = shown === disks.length;
        const deletable = disks.filter(canDelete).length;
        const allDelete = deletable === disks.length;
        return (
          <section key={p.id}>
            <h2 className="sp">Discos de {p.name}</h2>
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
