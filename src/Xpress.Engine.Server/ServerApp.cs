using System.Net;
using Xpress.Engine.Convert;
using Xpress.Engine.Copy;
using Xpress.Engine.Index;
using Xpress.Engine.Server.Modules.Convert;
using Xpress.Engine.Server.Modules.Copy;
using Xpress.Engine.Server.Modules.Index;
using Xpress.Engine.Server.Shared;
using Xpress.Engine.Server.Shared.Errors;

namespace Xpress.Engine.Server;

/// <summary>Monta el servidor: los módulos, el JSON, el contrato, los errores y las rutas.</summary>
internal static class ServerApp
{
    /// <summary>Un servidor con sus módulos, que cierran con él. Solo escucha en este equipo.</summary>
    public static WebApplication Build(ServerOptions options)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, options.Port));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services
            .AddCopyModule(options.ForCopy)
            .AddIndexModule(options.IndexFolder, options.HasTables)
            .AddConvertModule(options.ConvertFolder, options.ToolsFolder)
            .AddWebAccess()
            .AddJsonFormat()
            .AddContract()
            .AddErrorHandling(services => services.GetRequiredService<CopyEngine>().Culture);   // el último

        var app = builder.Build();
        app.Services.GetRequiredService<CopyEngine>();   // desde ya: se cierra aunque nadie pida nada
        app.Services.GetRequiredService<DiskIndex>();     // desde ya: se pone al día
        app.Services.GetRequiredService<ConvertEngine>();   // desde ya: sigue con lo que quedó en la cola
        app.UseOnlyFromHere();   // antes que nada: a otra página no se le hace caso
        app.UseCors();
        app.UseAccessKey(options.Key);   // después de CORS: el navegador pregunta primero, y sin clave
        app.UseErrorHandling();
        app.MapOpenApi("/v1/openapi.json");
        app.MapGroup("/v1").WithResultStatus().MapEndpoints();
        return app;
    }
}
