namespace Xpress.Engine.Server.Services;

/// <summary>Estado de un destino como lo pinta la interfaz.</summary>
public static class TargetStates
{
    /// <summary>¿Le queda algo por hacer? (en curso, en cola, esperando un reintento o recopiando).</summary>
    public static bool HasWork(TargetSnapshot t) => t.Running.Count > 0 || t.FilesDone < t.FilesTotal || t.FilesRecopying > 0;

    /// <summary>off, cancelled, paused, copy, queued, errors, done o idle.</summary>
    public static string StateOf(TargetSnapshot t)
    {
        if (!t.IsConnected) return "off";
        var open = t.Running.Count > 0 || t.FilesTotal > t.FilesDone || t.FilesRecopying > 0;
        // Sin nada pendiente, «Cancelado» dice más que «En pausa».
        if (!open && t.FilesCancelledRecent > 0) return "cancelled";
        if (t.IsPaused) return "paused";
        if (t.Running.Count > 0) return "copy";
        if (open) return "queued";
        // Como el Copier: terminado con ficheros sin copiar no es «terminado» (verde), es «con errores».
        if (t.FilesFailed > 0) return "errors";
        if (t.FilesTotal + t.FilesSkipped > 0) return "done";
        return "idle";
    }
}
