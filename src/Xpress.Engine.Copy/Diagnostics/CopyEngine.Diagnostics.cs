using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Contadores internos de solo lectura, para comprobar los invariantes en las pruebas
/// (<c>StressTests</c>) y diagnosticar un test que no termina. No cambian nada.
/// </summary>
public sealed partial class CopyEngine
{
    /// <summary>Ticks de reconexión completados (prueba que una sonda colgada no para el bucle).</summary>
    internal int ReconnectTicks { get; private set; }

    /// <summary>Transferencias sin terminar.</summary>
    internal int ActiveTransferCount { get { lock (Sync) return _transfers.Count; } }
    internal int ActiveDestinationCount { get { lock (Sync) return _activeDestinations.Count; } }
    internal int ActiveReaderCount { get { lock (Sync) return _readers.Count; } }
    internal int ActiveIsolatedWriterCount { get { lock (Sync) return _targets.Count(t => t.Isolated is not null); } }

    /// <summary>Máximo de lecturas simultáneas observado por volumen. Debe ser siempre 1.</summary>
    internal IReadOnlyDictionary<string, int> MaxReadsByVolume
    {
        get { lock (Sync) return new Dictionary<string, int>(_maxReads, Planner.PathComparer); }
    }

    /// <summary>Volcado del estado interno, para diagnosticar un test que no termina.</summary>
    internal string DebugState()
    {
        lock (Sync)
        {
            var lines = new List<string> { $"SharedRam en uso: {Memory.Shared.InUse}/{Memory.Shared.Capacity}" };
            lines.AddRange(_targets.Select(t =>
                $"Destino {t.Id} pausado={t.IsPaused} aislado={t.IsIsolated} running={t.Running.Count} " +
                $"hechos={t.Deliveries.FilesDone}/{t.Deliveries.FilesTotal} ram={(t.IsolatedBudget?.InUse ?? 0)} " +
                $"escritor={(t.Isolated is null ? "no" : $"cola {t.Isolated.Pending.Count}")}"));
            lines.AddRange(_readers.Values.Select(r => $"Lector {r.Volume} cola={r.Pending.Count} {r.DebugState}"));
            lines.AddRange(_transfers.Values.Select(t =>
                $"T{t.Id} job={t.Job.Id} destino={t.Target.Id} estado={t.State} enCola={t.Queued} " +
                $"intentos={t.Attempts} cancelado={t.IsCancelled} {Path.GetFileName(t.DestinationPath)}"));
            return string.Join(Environment.NewLine, lines);
        }
    }
}
