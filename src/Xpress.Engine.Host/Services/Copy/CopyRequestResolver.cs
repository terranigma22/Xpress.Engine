namespace Xpress.Engine.Host.Services;

/// <summary>Una tirada ya resuelta: qué rutas, a qué destinos y con qué opciones.</summary>
public sealed record ResolvedCopy(List<string> Paths, List<Target> Targets, CopyOptions Options);

/// <summary>Convierte una <see cref="CopyRequest"/> en rutas, destinos y opciones del engine.</summary>
public sealed class CopyRequestResolver(CopyEngine engine, Settings settings, DeviceCatalog devices)
{
    /// <summary>Resuelve la petición. Si no se puede, devuelve null y <paramref name="error"/> dice por qué (en español).</summary>
    public ResolvedCopy? Resolve(CopyRequest request, out string? error)
    {
        error = Check(request, out var copy);
        return copy;
    }

    private string? Check(CopyRequest request, out ResolvedCopy? copy)
    {
        copy = null;
        var paths = request.Paths?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [];
        if (paths.Count == 0) return "No hay nada que copiar.";
        var targets = request.TargetIds is { Length: > 0 } ids
            ? engine.Targets.Where(t => ids.Contains(t.Id)).ToList()
            : engine.Targets.Where(t => t.IsConnected && devices.IsVisible(t)).ToList();
        if (targets.Count == 0) return "No hay destinos activos. Activa algún dispositivo.";
        var mode = request.Mode?.ToLowerInvariant() switch
        {
            null or "" or "copy" => (CopyMode?)CopyMode.Copy,
            "differences" => CopyMode.Differences,
            "mirror" => CopyMode.Mirror,
            "sync" => CopyMode.Sync,
            _ => null,
        };
        if (mode is null) return $"Modo desconocido: {request.Mode}";
        // Mover: el engine borra (o manda a la papelera) cada origen cuando todos sus destinos lo tienen.
        MoveOptions? move = null;
        if (!string.IsNullOrWhiteSpace(request.Move))
        {
            move = request.Move.ToLowerInvariant() switch
            {
                "delete" => new MoveOptions { Removal = SourceRemoval.Delete },
                "recycle" => new MoveOptions { Removal = SourceRemoval.Recycle },
                _ => null,
            };
            if (move is null) return $"Forma de mover desconocida: {request.Move}";
            if (mode != CopyMode.Copy) return "Mover solo se puede con el modo Copiar.";
        }
        // Cada destino con la estructura de su categoría (discos y red, memorias, celulares), como el
        // Copier; «onlyFiles» es el clic derecho: fuerza Ficheros salvo con Carpeta personalizada.
        // Soltado dentro de una carpeta del explorador: un fichero queda en ella; una carpeta, dentro con lo suyo.
        Structure? into = null;
        if (request.Explorer == true || !string.IsNullOrWhiteSpace(request.Folder))
        {
            if (targets.Count != 1) return "Soltar en una carpeta es para un solo destino.";
            try
            {
                into = request.Explorer == true
                    ? settings.ExplorerStructureFor(devices.DeviceOf(targets[0].Root)?.Kind, request.Folder)
                    : Structure.Inside(request.Folder!);
            }
            catch (ArgumentException e) { return engine.Describe(e); }   // en el idioma del engine, por su código
        }
        var options = new CopyOptions
        {
            StructureOf = t => into ?? settings.StructureFor(devices.DeviceOf(t.Root)?.Kind),
            OnlyFiles = request.OnlyFiles ?? false,
            Mode = mode.Value,
            Move = move,
        };
        copy = new ResolvedCopy(paths, targets, options);
        return null;
    }
}
