namespace Xpress.Engine.Server.Endpoints;

/// <summary>Buscar el destino de la ruta <c>/api/targets/{id}</c> y traducir los errores del engine.</summary>
internal static class TargetLookup
{
    /// <summary>
    /// Ejecuta <paramref name="action"/> con el destino: 404 si no existe; 400 con el mensaje si el
    /// engine se niega (ruta fuera, raíz, fichero en copia…).
    /// </summary>
    public static IResult WithTarget(this CopyEngine engine, int id, Func<Target, IResult> action)
    {
        var target = engine.FindTarget(id);
        if (target is null) return Results.NotFound();
        try { return action(target); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }
}
