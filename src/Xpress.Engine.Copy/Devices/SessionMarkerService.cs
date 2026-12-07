namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// La marca de sesión en cada dispositivo: se deja antes de escribir y se quita cuando el destino
/// se queda sin trabajo. Cada destino tiene su candado de marca; dentro de él se puede coger el del
/// núcleo para mirar si queda trabajo (orden fijo: marca → núcleo, nunca al revés).
/// </summary>
internal sealed class SessionMarkerService(Lock coreSync, BackgroundWork background, CancellationToken shutdown)
{
    /// <summary>Antes de escribir en un dispositivo: deja su marca si aún no la tiene. Nunca bloquea la copia.</summary>
    public void Ensure(Target target)
    {
        if (!target.Config.SessionMarker) return;
        lock (target.Marker.Lock)
        {
            if (target.Marker.OnDisk) return;
            try
            {
                SessionMarker.Write(target.Root, target.SessionId);
                target.Marker.OnDisk = true;
                target.Marker.Failed = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Si el dispositivo sigue ahí, no admite la marca (llena, solo lectura...): se
                // reconocerá por identidad y ficheros completados. Si se acaba de desconectar, no
                // cuenta: lo detectará la escritura del fichero.
                if (target.RootExists) target.Marker.Failed = true;
            }
        }
    }

    /// <summary>Si el dispositivo ya no tiene trabajo, quita su marca. E/S fuera del candado del núcleo.</summary>
    public void ReleaseIfIdle(Target target)
    {
        // Al cerrar el engine, lo que queda se cancela, pero sigue pendiente en el diario: la marca se
        // queda para reconocer el dispositivo al continuar.
        if (shutdown.IsCancellationRequested) return;
        lock (target.Marker.Lock)
        {
            bool open;
            lock (coreSync) open = target.Work.HasOpenWork;
            // Con ficheros fallidos que se copiarán al volver, la marca se queda: es la que lo reconoce.
            lock (coreSync) open |= target.Work.Failed.Any(f => f.Transient);
            if (open || !target.Marker.OnDisk || !target.IsConnected) return;
            try
            {
                SessionMarker.Delete(target.Root);
                target.Marker.OnDisk = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Se reintentará la próxima vez que el destino quede sin trabajo.
            }
        }
    }

    /// <summary>
    /// Igual que <see cref="ReleaseIfIdle"/>, pero para llamarlo con el candado del núcleo cogido:
    /// se hace en otro hilo. El cierre del engine lo espera: después no se toca el disco.
    /// </summary>
    public void ReleaseLater(Target target) => background.Add(Task.Run(() => ReleaseIfIdle(target)));
}
