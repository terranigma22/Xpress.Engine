using Xpress.Engine.Host.Services.Live;

namespace Xpress.Engine.Host.Services.Telegram;

/// <summary>Cómo está Telegram, para la interfaz local. El token nunca sale: solo si lo hay y de qué bot es.</summary>
public sealed record TelegramStatus(
    bool Available, bool Enabled, bool HasToken, string? Bot, string Chat, int Interval,
    string? Error, DateTimeOffset? LastSent);

/// <summary>
/// Cada <see cref="Settings.TelegramInterval"/> segundos mira lo que enseña la página en vivo y lo
/// publica en el canal (<see cref="TelegramPublisher"/>), sin el fichero en curso ni rutas. Apagado,
/// o sin bot o sin canal, no llama a nadie. Un fallo de Telegram se anota en el registro (una vez,
/// hasta que cambie) y nunca toca la copia.
/// </summary>
public sealed class TelegramNotifier(
    XpressTelegramOptions options, TelegramClient client, Settings settings,
    SnapshotBuilder snapshots, DeviceCatalog devices, EventFeed feed) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _noted;

    internal TelegramPublisher Publisher { get; } = new(client, TimeProvider.System);

    public TelegramStatus Status()
    {
        var t = settings.Telegram();
        return new TelegramStatus(true, t.Enabled, settings.TelegramToken() is not null,
            t.Bot is { Length: > 0 } bot ? bot : null, t.Chat, t.Interval, Publisher.LastError, Publisher.LastSent);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Period());
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await TickAsync(ct);
                timer.Period = Period();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Se cierra la app: lo publicado se queda como está.
        }
    }

    private TimeSpan Period() => TimeSpan.FromSeconds(settings.Telegram().Interval);

    /// <summary>Una vuelta (también la usan las pruebas, sin esperar al reloj).</summary>
    internal async Task TickAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var t = settings.Telegram();
            if (!t.Enabled || t.Chat.Length == 0 || settings.TelegramToken() is not { } token)
            {
                Publisher.Reset();
                return;
            }
            // Nunca el fichero en curso: el canal no publica nombres de fichero, aunque la página en vivo los enseñe.
            var state = LiveStates.Build(snapshots, devices, showFiles: false);
            var budget = Math.Max(2, options.CallsPerMinute * t.Interval / 60);
            try
            {
                await Publisher.PublishAsync(state, token, t.Chat, budget, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Note($"Telegram: {e.Message}");
                return;
            }
            Note(Publisher.LastError is { } error ? $"Telegram: {error}" : null);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Al registro solo cuando cambia: un canal mal puesto no llena el registro cada 15 s.
    private void Note(string? error)
    {
        if (error == _noted) return;
        if (error is not null) feed.Note(error, "bad");
        else if (_noted is not null) feed.Note("Telegram vuelve a publicar", "ok");
        _noted = error;
    }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }
}
