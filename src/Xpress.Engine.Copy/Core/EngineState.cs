namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// El estado transaccional del engine: destinos, transferencias sin terminar y rutas de destino
/// ocupadas, con su único candado (<see cref="Sync"/>). Completar, cancelar o reencolar un fichero
/// toca varias de estas piezas a la vez, así que comparten candado.
/// <para>Orden de candados: el de un servicio (diario, marca de sesión…) puede coger este dentro del
/// suyo; con este cogido solo se cogen candados hoja (explorador, índice, memoria).</para>
/// </summary>
internal sealed class EngineState
{
    private long _transferIds;
    private long _jobIds;
    private int _targetIds;

    /// <summary>El candado del núcleo.</summary>
    public Lock Sync { get; } = new();

    /// <summary>Los destinos registrados. Bajo el candado.</summary>
    public List<Target> Targets { get; } = [];

    /// <summary>Transferencias no terminadas, por id (para cancelar). Las terminadas se quitan. Bajo el candado.</summary>
    public Dictionary<long, Transfer> Transfers { get; } = [];

    /// <summary>Rutas de destino con una transferencia no terminada: nunca dos copias hacia el mismo fichero. Bajo el candado.</summary>
    public Dictionary<string, Transfer> ActiveDestinations { get; } = new(Planner.PathComparer);

    /// <summary>Bucles de lectores y escritores que ya salieron: el cierre los espera. Bajo el candado.</summary>
    public List<Task> FinishedLoops { get; } = [];

    public long NextTransferId() => Interlocked.Increment(ref _transferIds);

    public long NextJobId() => Interlocked.Increment(ref _jobIds);

    /// <summary>Bajo el candado.</summary>
    public int NextTargetId() => ++_targetIds;
}
