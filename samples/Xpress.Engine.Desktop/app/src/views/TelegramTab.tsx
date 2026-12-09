import { useEffect, useState } from 'react';
import { api, type TelegramStatus } from '../api';
import { Dropdown } from '../Dropdown';
import { Icon } from '../icons';

const intervals = [10, 15, 30, 60];

/**
 * Telegram: la app publica en el canal del usuario un mensaje por dispositivo que se actualiza
 * mientras copia y, al terminar, lo borra y manda un aviso con los ficheros y lo que pesan. Cada uno
 * usa su propio bot.
 */
export function TelegramTab() {
  const [status, setStatus] = useState<TelegramStatus | null>(null);
  const [failed, setFailed] = useState(false);
  const [token, setToken] = useState('');
  const [editingToken, setEditingToken] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);

  useEffect(() => {
    let alive = true;
    const load = () => api.telegram()
      .then(s => { if (alive) { setStatus(s); setFailed(false); } })
      .catch(() => { if (alive) setFailed(true); /* el publicador avisa en su propio estado */ });
    load();
    // El último error o envío cambia solo, mientras se copia.
    const timer = window.setInterval(load, 5000);
    return () => { alive = false; window.clearInterval(timer); };
  }, []);

  const run = (action: () => Promise<TelegramStatus>, done?: string) => {
    if (busy) return;
    setBusy(true);
    setMessage(null);
    action()
      .then(s => { setStatus(s); if (done) setMessage({ text: done, ok: true }); })
      .catch(e => setMessage({ text: e instanceof Error ? e.message : String(e), ok: false }))
      .finally(() => setBusy(false));
  };
  const saveToken = () => {
    const t = token.trim();
    if (!t) return;
    run(() => api.setTelegram({ token: t }).then(s => { setToken(''); setEditingToken(false); return s; }), 'Bot conectado.');
  };

  if (!status) return (
    <div className="page wide" role="tabpanel">
      <h2>Telegram</h2>
      <p className="mute">{failed ? 'No se pudo hablar con el publicador de Telegram de la app.' : 'Cargando…'}</p>
    </div>
  );
  if (!status.available)
    return <div className="page wide" role="tabpanel"><h2>Telegram</h2><p className="mute">Este servidor no puede publicar en Telegram.</p></div>;

  const showTokenInput = !status.hasToken || editingToken;
  const ready = status.hasToken && status.chat.length > 0;

  return (
    <div className="page wide" role="tabpanel">
      <h2>Telegram</h2>
      <p className="mute">Publica en tu canal cómo va cada dispositivo: un mensaje que se actualiza mientras copia (sin sonar) y, al terminar, un aviso con los ficheros copiados y lo que pesan. El mensaje de progreso se borra al acabar. Nunca se publican rutas del equipo ni nombres de fichero.</p>
      <div className="devlist">
        <label className="dev">
          <Icon name="send" size={16} />
          <div className="dinfo">
            <span>Publicar en el canal</span>
            <small>{status.enabled ? `Encendido: se actualiza cada ${status.interval} s` : ready ? 'Apagado' : 'Primero el bot y el canal'}</small>
          </div>
          <button className="switch" role="switch" aria-checked={status.enabled} aria-label="Publicar en el canal" disabled={busy || (!ready && !status.enabled)}
            onClick={e => { e.preventDefault(); run(() => api.setTelegram({ enabled: !status.enabled })); }} />
        </label>
        <label className="dev">
          <Icon name="gear" size={16} />
          <div className="dinfo">
            <span>Bot</span>
            <small>{status.hasToken && !editingToken ? `@${status.bot ?? '?'} conectado` : 'El token que te da @BotFather (paso 1)'}</small>
          </div>
          {showTokenInput ? (
            <>
              <input type="password" autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} className="txtin"
                placeholder="1234567890:AAE…" value={token} onChange={e => setToken(e.target.value)} aria-label="Token del bot"
                onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); saveToken(); } }} />
              <button className="dbtn" disabled={busy || !token.trim()} onClick={e => { e.preventDefault(); saveToken(); }}>Guardar</button>
              {editingToken && <button className="dbtn" disabled={busy} onClick={e => { e.preventDefault(); setEditingToken(false); setToken(''); }}>Cancelar</button>}
            </>
          ) : (
            <>
              <button className="dbtn" disabled={busy} onClick={e => { e.preventDefault(); setEditingToken(true); }}>Cambiar</button>
              <button className="dbtn" disabled={busy} onClick={e => { e.preventDefault(); run(() => api.setTelegram({ token: '' }), 'Bot quitado.'); }}>Quitar</button>
            </>
          )}
        </label>
        <label className="dev">
          <Icon name="help" size={16} />
          <div className="dinfo">
            <span>Canal</span>
            <small>@nombre del canal, o su enlace t.me/…</small>
          </div>
          <input autoCorrect="off" autoCapitalize="off" autoComplete="off" spellCheck={false} className="txtin" key={status.chat}
            defaultValue={status.chat} placeholder="@micanal" aria-label="Canal de Telegram"
            onBlur={e => e.target.value.trim() !== status.chat && run(() => api.setTelegram({ chat: e.target.value }))}
            onKeyDown={e => e.key === 'Enter' && (e.target as HTMLInputElement).blur()} />
        </label>
        <label className="dev">
          <Icon name="clock" size={16} />
          <div className="dinfo">
            <span>Actualizar cada</span>
            <small>Con muchos dispositivos a la vez, Telegram limita: mejor 15 s o más</small>
          </div>
          <Dropdown label="Actualizar cada" value={String(status.interval)} onChange={v => run(() => api.setTelegram({ interval: Number(v) }))}
            options={(intervals.includes(status.interval) ? intervals : [...intervals, status.interval].sort((a, b) => a - b))
              .map(v => ({ value: String(v), label: `${v} s` }))} />
        </label>
        <label className="dev">
          <Icon name="check" size={16} />
          <div className="dinfo">
            <span>Probar</span>
            <small>Manda un mensaje de prueba: si aparece en el canal, todo está bien</small>
          </div>
          <button className="dbtn" disabled={busy || !ready} onClick={e => { e.preventDefault(); run(api.testTelegram, 'Mensaje de prueba enviado: míralo en el canal.'); }}>Probar</button>
        </label>
      </div>
      {message && <p className={`mute note ${message.ok ? 'ok' : 'bad'}`} role="status">{message.text}</p>}
      {!message && status.enabled && status.error && <p className="mute note bad" role="status">Telegram: {status.error}</p>}

      <h2 className="sp">Cómo se configura (una sola vez)</h2>
      <ol className="mute steps">
        <li><b>Crea tu bot.</b> En Telegram busca <b>@BotFather</b> (con la marca azul de cuenta oficial), escríbele <code>/newbot</code>, ponle un nombre y un usuario que termine en «bot». Te responde con el <b>token</b>: cópialo entero y pégalo arriba en «Bot».</li>
        <li><b>Hazlo administrador de tu canal.</b> En el canal: nombre del canal → Administradores → Añadir administrador → busca tu bot → activa «Publicar mensajes» → Guardar. Sin esto el bot no puede publicar.</li>
        <li><b>Escribe el canal y prueba.</b> Pon arriba el @nombre del canal, pulsa «Probar» y mira que llega el mensaje. Después enciende «Publicar en el canal».</li>
      </ol>
      <p className="mute note">El token es como una contraseña del bot: se guarda solo en este equipo, no sale en los registros exportados y no se vuelve a enseñar. Si alguien lo ve, pide otro a @BotFather con <code>/revoke</code>.</p>
    </div>
  );
}
