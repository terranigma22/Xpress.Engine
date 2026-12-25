using Xpress.Engine.Copy.Core;

namespace Xpress.Engine.Copy.Features.Connection;

/// <summary>
/// La E/S de la conexión: mirar los destinos, vigilar uno tras un error y dejar su marca. Todo con plazo
/// (<see cref="EngineTimings.ProbeTimeout"/>): lo colgado cuenta como «no se sabe» (o «no responde») y
/// se sigue vigilando aparte (<see cref="ProbeKit.Abandoned"/>), que cerrar el motor no espera.
/// </summary>
internal sealed class ConnectionWorker(ProbeKit kit, IDevices devices, TimeSpan patience)
{
    /// <summary>
    /// Windows no deja cambiar un fichero mientras alguien lo lee, aunque sea un instante: el antivirus, o quien mira la nota.
    /// </summary>
    private const int _markerTries = 5;
    private static readonly TimeSpan _markerWait = TimeSpan.FromMilliseconds(100);

    public void Register(Routes routes)
    {
        routes.Effect<WatchTargets>(watch => kit.Work.Track(WatchAsync(watch.Looks)));
        routes.Effect<CheckDevice>(check => kit.Work.Track(CheckAsync(check)));
        routes.Effect<WriteMarker>(write => kit.Work.Track(WriteMarkerAsync(write)));
        routes.Effect<CleanParts>(clean => kit.Work.Track(kit.TryAsync(() =>
        {
            foreach (var part in clean.Parts)
            {
                devices.At(clean.Root).Writer.Discard(DevicePath.Join(clean.Root, part));
            }

            return true;
        })));
    }

    private async Task WatchAsync(IReadOnlyList<TargetLook> looks)
    {
        var seen = await Task.WhenAll(looks.Select(LookAsync)).ConfigureAwait(false);
        kit.Inbox.Post(new TargetsWatched(seen));
    }

    private async Task<TargetSeen> LookAsync(TargetLook look)
    {
        var (answered, seen) = await kit.AskAgainAsync((nameof(WatchTargets), look.Root), () => See(look)).ConfigureAwait(false);
        return answered && seen is not null ? seen : new TargetSeen(look.Target, RootAnswer.Unknown, false, null, false);
    }

    private TargetSeen See(TargetLook look)
    {
        var device = devices.At(look.Root);
        if (!device.Presence.RootExists(look.Root))
        {
            return new TargetSeen(look.Target, RootAnswer.Gone, false, null, false);
        }

        var (read, marker, damaged) = look.ReadMarker ? device.Marker.Look(look.Root) : new(false, null);
        var evidence = !look.Connected && marker is null && device.HasAny(look.Root, look.Sample);
        return new TargetSeen(look.Target, RootAnswer.There, read, marker, evidence, damaged);
    }

    /// <summary>Vigila el destino durante el plazo: en cuanto deja de responder, se desconectó.</summary>
    private async Task CheckAsync(CheckDevice check)
    {
        var until = kit.Time.GetUtcNow() + kit.Timings.DeviceProbeWindow;
        while (true)
        {
            var (answered, responds) = await kit.AskAgainAsync((nameof(CheckDevice), check.Root), () => devices.At(check.Root).Presence.Responds(check.Root)).ConfigureAwait(false);
            // No contestar no es haberse ido: está colgado. Quien se va lo dice, o lo nota la vigilancia de cada segundo.
            if (!answered)
            {
                break;
            }

            if (!responds)
            {
                kit.Inbox.Post(new DeviceChecked(check.Target, Responds: false));
                return;
            }
            if (kit.Time.GetUtcNow() >= until)
            {
                break;
            }

            await Task.Delay(kit.Timings.DeviceProbeEvery, kit.Time).ConfigureAwait(false);
        }
        kit.Inbox.Post(new DeviceChecked(check.Target, Responds: true));
    }

    private async Task WriteMarkerAsync(WriteMarker write)
    {
        for (var left = _markerTries; ; left--)
        {
            // No es mirar: se asegura en el aparato, y uno lento tarda. Sin marca no se le reconocería.
            var (answered, written) = await kit.TryAsync(() => TryWriteMarker(write), patience).ConfigureAwait(false);
            if (written || !answered || left == 1)
            {
                kit.Inbox.Post(new MarkerWritten(write, answered && written));
                return;
            }

            await Task.Delay(_markerWait, kit.Time).ConfigureAwait(false);
        }
    }

    private bool TryWriteMarker(WriteMarker write)
    {
        try
        {
            devices.At(write.Root).Marker.Write(write.Root, write.Session, write.Note);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
