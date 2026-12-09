namespace Xpress.Engine.Host.Endpoints;

/// <summary>Todos los endpoints del host (<c>/api/…</c> y la documentación en <c>/docs</c>) de una vez.</summary>
public static class XpressEngineEndpoints
{
    public static IEndpointRouteBuilder MapXpressEngine(this IEndpointRouteBuilder app)
    {
        app.MapHealthEndpoints();
        app.MapSnapshotEndpoints();
        app.MapSettingsEndpoints();
        app.MapDevicesEndpoints();
        app.MapNetworkSharesEndpoints();
        app.MapNetworkEndpoints();
        app.MapLiveEndpoints();
        app.MapTelegramEndpoints();
        app.MapTargetsEndpoints();
        app.MapExplorerEndpoints();
        app.MapWorkEndpoints();
        app.MapReadersEndpoints();
        app.MapCopyEndpoints();
        app.MapRemoveEndpoints();
        app.MapTodayEndpoints();
        app.MapSessionsEndpoints();
        app.MapDocsEndpoints();
        return app;
    }
}
