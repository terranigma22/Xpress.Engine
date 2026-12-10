using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

public sealed partial class CopyEngine
{
    /// <summary>
    /// Mide el libre justo en el hueco entre dos ficheros de un destino: el anterior ya está cerrado
    /// (renombrado o abortado) y el siguiente aún no se ha abierto, así que no hay parcial abierto y
    /// el valor del sistema es exacto. Si no toca medir o ya hay una medida en marcha, vuelve al
    /// instante; los demás destinos siguen copiando.
    /// El driver puede ser lento (red): se mide fuera del candado y con el token del carril, que
    /// incluye el cierre del engine y la desconexión del destino.
    /// </summary>
    internal async Task MeasureFreeAtBoundaryAsync(Target target, CancellationToken token)
    {
        lock (Sync)
        {
            var now = Clock.UtcNow;
            if (target.Work.FreeSampling) return;
            if (!target.Work.FreeStale && now - target.Work.LastFreeUtc < Timings.FreeSpaceInterval) return;
            target.Work.FreeSampling = true;
            target.Work.LastFreeUtc = now;
        }
        try
        {
            // Lo escrito antes de preguntar: lo que se escriba mientras tanto ya no cuenta dos veces.
            var written = target.Speed.Written;
            long? free;
            try
            {
                free = await Task.Run(() =>
                {
                    try { return target.Driver.FreeSpace(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (long?)null; }
                }, token).WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Se corta mientras se mide: que se vuelva a preguntar en el siguiente hueco.
                lock (Sync) target.Work.FreeStale = true;
                throw;
            }
            lock (Sync)
            {
                // Sin parcial abierto la medida es exacta: vale tal cual y deja de estar vieja.
                target.Work.NoteFree(free, written);
                target.Work.FreeStale = false;
            }
            // Con más sitio que antes, lo de «No caben» puede entrar ya.
            if (free is long known) FreeSampled(target, known);
        }
        finally
        {
            lock (Sync) target.Work.FreeSampling = false;
        }
    }
}
