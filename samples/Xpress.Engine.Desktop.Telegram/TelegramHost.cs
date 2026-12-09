using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xpress.Engine.Desktop.Telegram;

/// <summary>
/// La app local del publicador: solo escucha en 127.0.0.1 y solo sirve <c>/api/telegram</c>. La usa
/// la ventana de la demo; el resto del motor no sabe que existe.
/// </summary>
public static class TelegramHost
{
    public static WebApplication Create(TelegramHostOptions options)
    {
        var builder = WebApplication.CreateSlimBuilder();
        if (options.Port == 0) builder.WebHost.UseUrls("http://127.0.0.1:0");
        else builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, options.Port));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        });
        // Solo la interfaz local (Vite en desarrollo y la ventana de Tauri), como el host del engine.
        builder.Services.AddCors(o => o.AddDefaultPolicy(policy => policy
            .SetIsOriginAllowed(origin => origin.StartsWith("http://localhost", StringComparison.Ordinal)
                || origin.StartsWith("http://127.0.0.1", StringComparison.Ordinal)
                || origin.StartsWith("tauri://", StringComparison.Ordinal)
                || origin.StartsWith("http://tauri.localhost", StringComparison.Ordinal))
            .AllowAnyHeader().AllowAnyMethod()));

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(_ => TelegramSettings.Load(options.DataDir));
        builder.Services.AddSingleton<TelegramClient>();
        builder.Services.AddSingleton<SnapshotClient>();
        builder.Services.AddSingleton<TelegramService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<TelegramService>());

        var app = builder.Build();
        app.UseCors();
        app.MapTelegramEndpoints();
        return app;
    }
}
