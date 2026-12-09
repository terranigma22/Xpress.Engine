using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Xpress.Engine.Desktop.Telegram.Tests;

/// <summary>El publicador de la demo, con una Bot API y un motor de mentira y su propia carpeta de datos.</summary>
public sealed class TelegramHostFixture : IAsyncLifetime
{
    public FakeTelegram Telegram { get; private set; } = null!;
    public FakeEngine Engine { get; private set; } = null!;
    public WebApplication App { get; private set; } = null!;
    public HttpClient Http { get; private set; } = null!;
    public string DataDir { get; private set; } = null!;

    public TelegramSettings Settings => App.Services.GetRequiredService<TelegramSettings>();
    public TelegramService Service => App.Services.GetRequiredService<TelegramService>();

    public async ValueTask InitializeAsync()
    {
        Telegram = await FakeTelegram.StartAsync();
        Engine = await FakeEngine.StartAsync();
        DataDir = Directory.CreateTempSubdirectory("xpress-telegram-").FullName;
        App = TelegramHost.Create(new TelegramHostOptions
        {
            Port = 0,
            EngineBase = Engine.BaseUri,
            ApiBase = Telegram.BaseUri,
            Timeout = TimeSpan.FromSeconds(5),
            DataDir = DataDir,
        });
        // Las pruebas dan las vueltas a mano (TickAsync); el reloj de fondo no llega a 15 s.
        await App.StartAsync();
        Http = new HttpClient { BaseAddress = new Uri(App.Urls.First() + "/") };
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        await Engine.DisposeAsync();
        await Telegram.DisposeAsync();
        try
        {
            Directory.Delete(DataDir, recursive: true);
        }
        catch (IOException)
        {
            // Un fichero aún abierto en Windows: la carpeta temporal se queda, no importa.
        }
    }
}
