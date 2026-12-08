namespace Xpress.Engine.Host.Services;

// Ajustes por dispositivo: indexado, tipo elegido a mano, visibilidad y borrado.
public sealed partial class Settings
{
    // Indexado por categoría, como la estructura: por defecto solo la raíz (el primer nivel visible).
    // Recorrer todo el dispositivo es una decisión manual.
    public string IndexDisk { get; set; } = "root";
    public string IndexMemory { get; set; } = "root";
    public string IndexCell { get; set; } = "root";

    // Profundidad elegida a mano por dispositivo (Id del volumen); sin entrada, la de su categoría.
    public Dictionary<string, string> IndexDepths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static IndexDepth ToIndexDepth(string? mode) => mode switch
    {
        "off" => IndexDepth.Off,
        "two" => IndexDepth.Two,
        "full" => IndexDepth.Full,
        _ => IndexDepth.Root,
    };

    private static string NormalizeIndex(string? mode) => mode is not null && IndexModes.Contains(mode) ? mode : "root";

    // Profundidad de la categoría, sin mirar la elegida a mano para el dispositivo.
    private string CategoryMode(string kind) => kind switch
    {
        "memory" => IndexMemory,
        "cell" => IndexCell,
        _ => IndexDisk,
    };

    /// <summary>Profundidad efectiva de un dispositivo: la suya si se eligió a mano; si no, la de su categoría.</summary>
    public IndexDepth IndexDepthFor(string id, string kind)
    {
        lock (_sync)
        {
            if (IndexDepths.TryGetValue(id, out var custom)) return ToIndexDepth(custom);
            return ToIndexDepth(CategoryMode(kind));
        }
    }

    /// <summary>Profundidad de la categoría del dispositivo, ignorando la elegida a mano para él.</summary>
    public IndexDepth CategoryDepthFor(string kind)
    {
        lock (_sync) return ToIndexDepth(CategoryMode(kind));
    }

    /// <summary>
    /// Fija la profundidad de esos dispositivos. <paramref name="mode"/> null quita el override y
    /// vuelve a la de su categoría. Si coincide con la de la categoría, tampoco se guarda.
    /// </summary>
    public void SetIndexDepth(IEnumerable<(string Id, string Kind)> devices, string? mode)
    {
        lock (_sync)
        {
            var wanted = mode is null ? null : NormalizeIndex(mode);
            foreach (var (id, kind) in devices)
            {
                var category = NormalizeIndex(CategoryMode(kind));
                if (wanted is null || wanted == category) IndexDepths.Remove(id);
                else IndexDepths[id] = wanted;
            }
            Save();
        }
    }

    // Tipo elegido a mano (clic derecho), por Id del volumen, como CustomDeviceType del Copier.
    public Dictionary<string, string> CustomKinds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Visible o no (como «Ocultar» del Copier), por Id del volumen. Sin entrada: visible, salvo el del equipo.
    public Dictionary<string, bool> Visibility { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool VisibleFor(string id, bool isSystem)
    {
        lock (_sync) return Visibility.TryGetValue(id, out var visible) ? visible : !isSystem;
    }

    /// <summary>Muestra u oculta dispositivos (se recuerda al volver a conectarlos).</summary>
    public void SetVisible(IEnumerable<(string Id, bool IsSystem)> devices, bool visible)
    {
        lock (_sync)
        {
            foreach (var (id, isSystem) in devices)
                if (visible == !isSystem) Visibility.Remove(id); else Visibility[id] = visible;
            Save();
        }
    }

    // Se puede borrar desde el explorador, por Id del volumen. Sin entrada: sí, salvo en el del equipo.
    public Dictionary<string, bool> DeleteAllowed { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool CanDeleteFor(string id, bool isSystem)
    {
        lock (_sync) return DeleteAllowed.TryGetValue(id, out var allowed) ? allowed : !isSystem;
    }

    /// <summary>Deja o no borrar desde el explorador en esos dispositivos (se recuerda).</summary>
    public void SetCanDelete(IEnumerable<(string Id, bool IsSystem)> devices, bool allowed)
    {
        lock (_sync)
        {
            foreach (var (id, isSystem) in devices)
                if (allowed == !isSystem) DeleteAllowed.Remove(id); else DeleteAllowed[id] = allowed;
            Save();
        }
    }

    // Alias por Id del volumen: se enseña en lugar del nombre (Destinos, página en vivo, «Hoy»).
    public Dictionary<string, string> Aliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? AliasFor(string id)
    {
        // En mayúsculas también los guardados antes de normalizar.
        lock (_sync) return Aliases.TryGetValue(id, out var alias) ? Target.NormalizeAlias(alias) : null;
    }

    /// <summary>Pone el alias de un dispositivo; null o vacío lo quita.</summary>
    public void SetAlias(string id, string? alias)
    {
        lock (_sync)
        {
            if (Target.NormalizeAlias(alias) is { } normalized) Aliases[id] = normalized; else Aliases.Remove(id);
            Save();
        }
    }

    public string? KindFor(string id)
    {
        lock (_sync) return CustomKinds.TryGetValue(id, out var kind) ? kind : null;
    }

    /// <summary>Fija el tipo de un dispositivo; null vuelve al detectado.</summary>
    public void SetKind(string id, string? kind)
    {
        lock (_sync)
        {
            if (kind is null) CustomKinds.Remove(id); else CustomKinds[id] = kind;
            Save();
        }
    }
}
