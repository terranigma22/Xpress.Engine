using Xpress.Engine.Copy;
using Xpress.Engine.Explorer;
using Xpress.Engine.Server.Modules.Copy.Shared;
using Xpress.Engine.Server.Modules.Copy.Shared.Devices;
using Xpress.Engine.Server.Modules.Copy.Shared.Operations;

namespace Xpress.Engine.Server.Modules.Copy.Features.Live;

/// <summary>Junta la foto: lo que dice el motor, los dispositivos y las operaciones.</summary>
internal sealed class SnapshotTaker(CopyEngine engine, SeenDevices devices, ShownTargets shown, FileExplorer explorer, RunningOperations operations, RunningCopies running)
{
    public async Task<SnapshotView> TakeAsync()
    {
        var now = await engine.SnapshotAsync();
        List<OperationView> open = [];
        foreach (var operation in operations.Open)
        {
            open.Add(await OperationView.OfAsync(operation));
        }

        return new SnapshotView(
            now.IsPaused, [.. devices.Now.Select(d => DeviceView.Of(d, now.Targets, explorer))], [.. shown.In(now).Select(TargetView.Of)], [.. now.Readers.Select(SnapshotView.ReaderOf)],
            open, running.Moving, now.RamInUse, now.RamCapacity, SnapshotView.MachineRam.Now(now.SystemFreeRam), now.Health.Faults);
    }
}
