namespace Xpress.Engine.Host.Endpoints;

/// <summary>
/// Las acciones de un destino que no dependen de la pantalla de este equipo: las mismas desde la
/// interfaz local (<c>/api/targets/{id}/{action}</c>) y desde otro equipo (<c>/agent/v1/…</c>).
/// </summary>
internal static class TargetActions
{
    // Prioridad de 0 a 5: más prioridad, su lector lo atiende antes.
    public const int MaxPriority = 5;

    /// <summary>Hace la acción; false si no es una de estas (abrir y lanzar son solo locales).</summary>
    public static bool Apply(Target target, string action, int? delta)
    {
        switch (action)
        {
            case "pause": target.Pause(); break;
            case "resume": target.Resume(); break;
            case "cancel": target.Cancel(); break;
            case "retry": target.RetryFailed(); break;   // «Copiar ficheros con errores», como el Copier
            case "priority": target.Priority = Math.Clamp(target.Priority + (delta ?? 1), 0, MaxPriority); break;
            case "unpriority": target.Priority = 0; break;   // quita la prioridad
            default: return false;
        }
        return true;
    }

    /// <summary>Cómo se cuenta en el registro: «La Mac pausó Warehouse».</summary>
    public static string Verb(string action, int? delta) => action switch
    {
        "pause" => "pausó",
        "resume" => "reanudó",
        "cancel" => "canceló",
        "retry" => "reintentó los fallidos de",
        "priority" when delta < 0 => "bajó la prioridad de",
        "priority" => "subió la prioridad de",
        _ => "quitó la prioridad de",
    };
}
