import { useEffect, useState } from 'react';
import { api, formatBytes, type Device, type NetworkStatus } from '../api';
import { Icon } from '../icons';
import { isRemote, kindIcon } from '../model';

const peerOf = (d: Device) => d.id.slice('agent:'.length).split('|')[0];

/** La página «Red»: este equipo, los que hay en la red, emparejar y los discos de cada emparejado. */
export function NetworkView({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  return <div className="page wide"><NetworkPeers devices={devices.filter(isRemote)} fail={fail} /></div>;
}

/**
 * La app en otros equipos de la red. Se ven solos si están en la misma red (o se añaden por su
 * IP); para ver los discos de otro equipo, se empareja con el código que enseña su pantalla. Los
 * discos de los emparejados salen arriba, con el nombre del equipo (por ahora solo para verlos).
 */
function NetworkPeers({ devices, fail }: { devices: Device[]; fail: (e: unknown) => void }) {
  const [net, setNet] = useState<NetworkStatus | null>(null);
  const [address, setAddress] = useState('');
  const [pairing, setPairing] = useState<{ address: string; port: number; name: string } | null>(null);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [now, setNow] = useState(() => Date.now());

  useEffect(() => {
    let alive = true;
    const load = () => api.network().then(n => { if (alive) setNet(n); }).catch(() => { /* el servidor ya avisa en el registro */ });
    load();
    const timer = window.setInterval(() => { load(); setNow(Date.now()); }, 2000);
    return () => { alive = false; window.clearInterval(timer); };
  }, []);

  if (!net) return null;
  if (!net.enabled) {
    return (
      <section>
        <h2>Equipos en la red</h2>
        <p className="mute">La red está apagada en este equipo (el puerto 5200 está ocupado o se arrancó sin red).</p>
      </section>
    );
  }

  const run = (work: () => Promise<NetworkStatus>, done?: () => void) => {
    if (busy) return;
    setBusy(true);
    work().then(n => { setNet(n); done?.(); }).catch(fail).finally(() => setBusy(false));
  };
  const left = net.code ? Math.max(0, Math.round((Date.parse(net.code.expires) - now) / 1000)) : 0;

  return (
    <section>
      <h2 className="sp">Equipos en la red</h2>
      <p className="mute">
        Otros equipos con esta app en la misma red. Empareja una vez con el código que enseña el otro equipo y verás sus discos
        en esta lista. Este equipo es <b>{net.self?.name}</b>{net.self?.addresses.length ? <> ({net.self.addresses.join(', ')})</> : null}.
      </p>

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
      </div>

      {pairing && (
        <form className="netadd" onSubmit={e => { e.preventDefault(); run(() => api.networkPair(pairing.address, pairing.port, code), () => { setPairing(null); setCode(''); }); }}>
          <span>Código que enseña <b>{pairing.name}</b>:</span>
          <input className="txtin" value={code} onChange={e => setCode(e.target.value.toUpperCase())} disabled={busy} autoFocus
            autoCorrect="off" autoCapitalize="characters" autoComplete="off" spellCheck={false} placeholder="ABCD-EFGH" aria-label="Código de emparejamiento" />
          <button type="submit" className="chip" disabled={busy || code.replace(/[-\s]/g, '').length < 8}>Emparejar</button>
          <button type="button" className="chip" onClick={() => { setPairing(null); setCode(''); }}>Cancelar</button>
        </form>
      )}

      {(net.peers.length > 0 || net.found.length > 0) && (
        <ul className="netlist">
          {net.peers.map(p => (
            <li key={p.id}>
              <span className={`dot ${p.online ? 'ok' : p.checkedUtc ? 'bad' : 'mute'}`} aria-hidden="true">●</span>
              <span className="p" title={`${p.address}:${p.port}`}>{p.name} <span className="mute">{p.address}</span></span>
              <span className="mute">{p.online ? `Emparejado · ${p.devices} ${p.devices === 1 ? 'disco' : 'discos'}` : p.checkedUtc ? (p.error ?? 'No responde') : 'Conectando…'}</span>
              <button className="chip" disabled={busy} aria-label={`Quitar ${p.name}`} data-tip="Deja de estar emparejado (en los dos equipos)."
                onClick={() => run(() => api.networkUnpair(p.id))}><Icon name="x" size={12} />Quitar</button>
            </li>
          ))}
          {net.found.map(f => (
            <li key={f.id}>
              <span className="dot mute" aria-hidden="true">●</span>
              <span className="p" title={`${f.address}:${f.port}`}>{f.name} <span className="mute">{f.address}</span></span>
              <span className="mute">{f.manual ? 'Añadido por IP' : 'En la red'} · sin emparejar</span>
              <button className="chip" disabled={busy} onClick={() => { setPairing({ address: f.address, port: f.port, name: f.name }); setCode(''); }}>
                <Icon name="net" size={12} />Emparejar…
              </button>
            </li>
          ))}
        </ul>
      )}

      {net.peers.map(p => {
        const disks = devices.filter(d => peerOf(d) === p.id.replaceAll('-', ''));
        if (disks.length === 0) return null;
        return (
          <div key={p.id} className="peerdisks">
            <h3>Discos de {p.name}</h3>
            <ul className="netlist">
              {disks.map(d => {
                const used = d.totalBytes > 0 ? (d.totalBytes - d.freeBytes) / d.totalBytes : 0;
                return (
                  <li key={d.id}>
                    <Icon name={kindIcon(d.kind)} size={15} />
                    <span className="p">{d.name.replace(` · ${p.name}`, '')}</span>
                    <span className="mute">{d.format}</span>
                    <span className="usage" aria-hidden="true"><span style={{ width: `${Math.round(used * 100)}%` }} /></span>
                    <span className="mute">{formatBytes(d.freeBytes)} libres de {formatBytes(d.totalBytes)}</span>
                    <label className="mute" data-tip="Visible: sale en Destinos y recibe copias, como un disco enchufado aquí.">
                      <input type="checkbox" className="bigchk" checked={d.visible} aria-label={`${d.name} como destino`}
                        onChange={() => api.setDevicesVisible([d.id], !d.visible).catch(fail)} /> Destino
                    </label>
                  </li>
                );
              })}
            </ul>
          </div>
        );
      })}

      <form className="netadd" onSubmit={e => { e.preventDefault(); const a = address.trim(); if (a) run(() => api.networkProbe(a), () => setAddress('')); }}>
        <input className="txtin" value={address} onChange={e => setAddress(e.target.value)} disabled={busy}
          autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} placeholder="192.168.1.20" aria-label="IP del otro equipo" />
        <button type="submit" className="chip" disabled={!address.trim() || busy}
          data-tip="Si el otro equipo no sale solo (hay redes que no dejan anunciarse), búscalo por su IP.">
          <Icon name="search" size={14} />Buscar por IP
        </button>
      </form>
    </section>
  );
}
