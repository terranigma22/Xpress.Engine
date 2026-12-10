namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Un fichero pequeño copiado entero por su destino (<see cref="SmallFileCopy.Direct"/>), como en la
/// suite: el sistema copia del origen al parcial, se comprueba y se renombra. Sin trozos ni RAM del
/// engine. Lo usan el lector compartido (un carril por destino, uno tras otro) y el escritor aislado.
/// </summary>
internal static class DirectCopy
{
    /// <summary>
    /// Copia <paramref name="t"/>. Si falla, lanza: quien llama aborta el parcial
    /// (<paramref name="opened"/> se lo da en cuanto existe) y decide si es reintento, pausa o cancelación.
    /// </summary>
    public static async Task CopyAsync(CopyEngine engine, Transfer t, Action<ITargetPart> opened, CancellationToken token)
    {
        // Se relee tamaño y fecha: se copia el fichero tal como está ahora, no como se planificó.
        var file = engine.RefreshSource(t);
        engine.Markers.Ensure(t.Target);   // marca de sesión antes de escribir nada
        // Hueco entre ficheros: el anterior ya se cerró y este aún no se abrió. Se mide exacto.
        await engine.MeasureFreeAtBoundaryAsync(t.Target, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        engine.Io.OnRead(file.FullPath);
        var size = (int)Math.Min(file.Length, int.MaxValue);
        await engine.Io.BeforeReadAsync(file.FullPath, size).ConfigureAwait(false);
        await engine.Io.BeforeWriteAsync(t.Target, size).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        engine.OnStarted(t);

        var part = await PartFiles.CopyAsync(t, file.FullPath, partial => engine.NoteLeftover(t, partial), token).ConfigureAwait(false);
        opened(part);
        // Si el origen cambió mientras se copiaba, este intento no vale.
        Planner.EnsureUnchanged(file);
        token.ThrowIfCancellationRequested();
        for (var left = file.Length; left > 0; left -= int.MaxValue)
            engine.OnProgress(t, (int)Math.Min(left, int.MaxValue));
        await part.CompleteAsync(token).ConfigureAwait(false);
        engine.OnCompleted(t);
    }
}
