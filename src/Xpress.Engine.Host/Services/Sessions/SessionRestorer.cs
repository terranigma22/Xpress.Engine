namespace Xpress.Engine.Server.Services;

/// <summary>Enseñar y continuar sesiones: la copia sin terminar y las guardadas con nombre.</summary>
public sealed class SessionRestorer(CopyEngine engine, JobRegistry jobs, EventFeed feed, DeviceCatalog devices)
{
    /// <summary>Resumen de la sesión para la interfaz.</summary>
    public SessionView ViewOf(string? name, JournalSession session) => new(name, session.SavedUtc,
        [.. session.Targets.Select(t => new SessionDeviceView(t.Root, devices.NameOf(t.Root), t.Pending.Count + t.Failed.Count,
            t.Pending.Sum(f => f.Length) + t.Failed.Sum(f => f.Length)))],
        session.Files, session.Bytes);

    /// <summary>
    /// Continúa una sesión: cada dispositivo espera desconectado y sigue solo en cuanto se conecta.
    /// Devuelve el error (en español) o null si se continuó.
    /// </summary>
    public string? Continue(JournalSession session, string what)
    {
        try
        {
            var job = engine.Restore(session);
            if (job is not null) jobs.Add(job);
            feed.Note($"{what}: {session.Files} fichero{(session.Files == 1 ? "" : "s")} en {session.Targets.Count} dispositivo{(session.Targets.Count == 1 ? "" : "s")}; cada uno sigue al conectarlo", "acc");
            return null;
        }
        catch (ArgumentException e)
        {
            return $"No se puede continuar esa sesión: {e.Message}";
        }
    }
}
