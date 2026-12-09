using System.Text.Json;

namespace Xpress.Engine.Desktop.Telegram;

/// <summary>
/// Cada <see cref="TelegramSettings.Interval"/> segundos mira lo que enseña la página en vivo
/// (leyendo <c>/api/snapshot</c>) y lo publica en el canal (<see cref="TelegramPublisher"/>), sin el
/// fichero en curso ni rutas. Apagado, o sin bot o sin canal, no llama a nadie. Si el motor no
/// responde, se anota en el estado y se reintenta en la siguiente vuelta.
/// </summary>
public sealed class TelegramService(
    TelegramHostOptions options, TelegramClient client, TelegramSettings settings,
    SnapshotClient snapshots, TimeProvider time) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _engineError;

    internal TelegramPublisher Publisher { get; } = new(client, time);

    public TelegramStatus Status()
    {
        var t = settings.Snapshot();
        return new TelegramStatus(true, t.Enabled, settings.Token() is not null,
            t.Bot is { Length: > 0 } bot ? bot : null, t.Chat, t.Interval,
            Publisher.LastError ?? _engineError, Publisher.LastSent);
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

    private TimeSpan Period() => TimeSpan.FromSeconds(settings.Snapshot().Interval);

    /// <summary>Una vuelta (también la usan las pruebas, sin esperar al reloj).</summary>
    internal async Task TickAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var t = settings.Snapshot();
            if (!t.Enabled || t.Chat.Length == 0 || settings.Token() is not { } token)
            {
                Publisher.Reset();
                _engineError = null;
                return;
            }
            LiveState state;
            try
            {
                state = await snapshots.ReadAsync(ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
            {
                _engineError = "No se pudo leer el estado del motor de copia.";
                return;
            }
            _engineError = null;
            var budget = Math.Max(2, options.CallsPerMinute * t.Interval / 60);
            try
            {
                await Publisher.PublishAsync(state, token, t.Chat, budget, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _engineError = $"Telegram: {e.Message}";
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }
}
