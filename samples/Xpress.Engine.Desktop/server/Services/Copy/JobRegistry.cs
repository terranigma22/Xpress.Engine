namespace Xpress.Engine.Server.Services;

/// <summary>Los trabajos de copia lanzados desde el servidor (tiradas, clonados, sesiones y shell).</summary>
public sealed class JobRegistry
{
    private readonly Lock _sync = new();
    private readonly List<CopyJob> _jobs = [];

    public void Add(CopyJob job)
    {
        lock (_sync) _jobs.Add(job);
    }
}
