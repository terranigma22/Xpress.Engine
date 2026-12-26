using Xpress.Engine.Copy;
using Xpress.Engine.Server.Modules.Copy.Shared;
using Xpress.Engine.Server.Modules.Copy.Shared.Devices;
using Xpress.Engine.Server.Modules.Copy.Shared.Operations;

namespace Xpress.Engine.Server.Modules.Copy.Features.Live;

/// <summary>Cómo está todo en un instante.</summary>
/// <param name="IsPaused">La pausa general.</param>
/// <param name="Devices">Los conectados, sean destinos o no.</param>
/// <param name="Operations">Lo que se hace por detrás o espera su turno. Cómo acabó una se pregunta por su id.</param>
/// <param name="Moving">Los orígenes que unas copias se llevan a sus destinos. Lo que se mueve pegando está en <paramref name="Operations"/>.</param>
/// <param name="RamInUse">Lo leído que espera a escribirse, en bytes.</param>
/// <param name="RamCapacity">El techo de esa memoria.</param>
/// <param name="Faults">Fallos del propio motor desde que arrancó: no los de los ficheros.</param>
internal sealed record SnapshotView(bool IsPaused, IReadOnlyList<DeviceView> Devices, IReadOnlyList<TargetView> Targets, IReadOnlyList<SnapshotView.Reader> Readers,
    IReadOnlyList<OperationView> Operations, IReadOnlyList<string> Moving, long RamInUse, long RamCapacity, SnapshotView.MachineRam Machine, int Faults)
{
    /// <summary>La RAM del equipo, en bytes. Va a saltos: cambia sin parar y el canal solo avisa si algo cambia.</summary>
    /// <param name="Free">Libre; no viene si no se sabe.</param>
    /// <param name="Process">Lo que ocupa el servidor.</param>
    internal sealed record MachineRam(long Total, long? Free, long Process)
    {
        private const long _step = 64L * 1024 * 1024;

        public static MachineRam Now(long? free) => new(MemoryPresets.MachineRam(), free / _step * _step, Environment.WorkingSet / _step * _step);
    }

    /// <summary>La lectura de un disco de origen.</summary>
    /// <param name="FilesLeft">Lo que le falta, contando cada fichero una vez por destino.</param>
    /// <param name="FilesTotal">Lo leído y lo que le falta por leer, cada fichero una vez: para su barra.</param>
    /// <param name="Previous">El disco del que leía antes de cambiarlo.</param>
    internal sealed record Reader(
        Guid Id, string Volume, string? Previous, ReaderState State, bool IsPaused, int Parallel, int FilesLeft, long BytesLeft,
        int FilesRead, long BytesRead, int FilesTotal, long BytesTotal, double Speed, IReadOnlyList<Helper> Helpers, IReadOnlyList<ReadingNow> Reading);

    internal sealed record Helper(string Volume, string Folder);

    /// <param name="Targets">A qué destinos se lo da.</param>
    internal sealed record ReadingNow(string Volume, string Path, long Read, long Length, IReadOnlyList<int> Targets);

    public static Reader ReaderOf(ReaderSnapshot r) => new(
        r.Id, r.Volume, r.Previous, r.State, r.IsPaused, r.Parallel, r.Files, r.Bytes, r.Total.Files, r.Total.Bytes, r.Whole.Files, r.Whole.Bytes, Math.Round(r.Total.Speed),
        [.. r.Helpers.Select(h => new Helper(h.Volume, h.Folder))],
        [.. r.Reading.Select(f => new ReadingNow(f.Volume, f.Path, f.Read, f.Length, [.. f.Targets.Select(t => t.Value)]))]);
}
