namespace Xpress.Engine.Server.Services;

/// <summary>
/// Lleva a los destinos activos la profundidad de indexado que dicen los ajustes: la elegida a mano
/// para el dispositivo o, si no, la de su categoría. Es idempotente: si no cambia, el engine no
/// rehace nada.
/// </summary>
public static class IndexDepths
{
    public static void ApplyAll(CopyEngine engine, Settings settings)
    {
        foreach (var device in DeviceScanner.List(engine.Targets, settings)) Apply(engine, settings, device);
    }

    public static void Apply(CopyEngine engine, Settings settings, Device device)
    {
        if (device.TargetId is not { } id) return;
        engine.Targets.FirstOrDefault(t => t.Id == id)
            ?.SetIndexDepth(settings.IndexDepthFor(device.Id, device.Kind));
    }
}
