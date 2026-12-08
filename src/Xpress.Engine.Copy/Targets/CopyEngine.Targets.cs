using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Destinos: añadirlos, normalizar su raíz y validar su configuración.</summary>
public sealed partial class CopyEngine
{
    public Target AddTarget(string root, TargetConfig? config = null, DeviceIdentity? identity = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = NormalizeRoot(root);
        if (!Directory.Exists(full)) throw Texts.Error(m => new DirectoryNotFoundException(m), MessageCode.TargetNotFound, root);
        identity ??= DeviceIdentity.Empty;
        var marker = SessionMarker.Read(full);

        Target? reattached = null;
        Target created;
        lock (Sync)
        {
            // 1. La marca de sesión manda: es ese dispositivo, con certeza.
            var owner = marker is Guid id ? _state.Targets.FirstOrDefault(t => t.SessionId == id) : null;
            if (owner is { IsConnected: false })
            {
                Reattach(owner, full, "marca");
                reattached = owner;
            }
            else if (owner is not null && Planner.PathComparer.Equals(owner.Root, full))
            {
                return owner;   // el mismo dispositivo, registrado otra vez
            }
            else
            {
                // 2. Ya hay un destino conectado en esa ruta.
                var existing = _state.Targets.FirstOrDefault(t => t.IsConnected && Planner.PathComparer.Equals(t.Root, full));
                if (existing is not null && owner is null)
                {
                    if (config is not null && config != existing.Config)
                        throw Texts.Error(m => new InvalidOperationException(m), MessageCode.TargetOtherConfig, full);
                    return existing;
                }

                // 3. Sin marca: por identidad, solo con sesiones desconectadas, todas las claves
                //    comunes iguales y algún fichero ya completado presente en la nueva ruta.
                var candidates = owner is null && !identity.IsEmpty
                    ? _state.Targets.Where(t => !t.IsConnected && t.Identity.Matches(identity) && ReconnectMonitor.HasEvidence(t, full)).ToList()
                    : [];
                if (candidates.Count == 1)
                {
                    Reattach(candidates[0], full, "identidad");
                    reattached = candidates[0];
                }
                else
                {
                    config ??= new TargetConfig();
                    Validate(config);
                    created = new Target(this, _state.NextTargetId(), full, config, identity);
                    _state.Targets.Add(created);

                    if (candidates.Count > 1)
                        _hub.Publish(new ReconnectAmbiguous(created.Id, [.. candidates.Select(c => c.Id)]));
                    // Mismos datos que un dispositivo conectado (o una marca clonada): se acepta y se avisa.
                    var twin = owner ?? (identity.IsEmpty ? null
                        : _state.Targets.FirstOrDefault(t => t != created && t.IsConnected && t.Identity.Matches(identity)));
                    if (twin is not null) _hub.Publish(new DuplicateIdentity(created.Id, twin.Id));
                    return created;
                }
            }
        }
        AfterReattach(reattached!);
        return reattached!;
    }

    private static string NormalizeRoot(string root)
    {
        var full = Path.GetFullPath(root);
        // La raíz de un volumen ("G:\", "\\?\Volume{...}\", "/") conserva su barra final.
        return Path.GetPathRoot(full) is { } volumeRoot && Planner.PathComparer.Equals(full, volumeRoot)
            ? full
            : Path.TrimEndingDirectorySeparator(full);
    }

    /// <summary>Que el modo de escritura de <paramref name="config"/> sea posible con su trozo.</summary>
    internal void ValidateWriteMode(TargetConfig config)
    {
        if (config.WriteMode == WriteMode.Unbuffered)
        {
            var chunk = config.Read is IsolatedRead own ? own.Chunk : Options.SharedChunk;
            if (chunk % Internal.Unbuffered.Alignment != 0)
                throw Texts.Error(m => new ArgumentException(m), MessageCode.UnbufferedChunkAlignment, chunk, Internal.Unbuffered.Alignment);
        }
    }

    private void Validate(TargetConfig config)
    {
        // Sin caché, cada escritura empieza en un múltiplo del trozo: el trozo tiene que estar alineado.
        if (config.WriteMode == WriteMode.Unbuffered)
        {
            var chunk = config.Read is IsolatedRead own ? own.Chunk : Options.SharedChunk;
            if (chunk % Internal.Unbuffered.Alignment != 0)
                throw Texts.Error(m => new ArgumentException(m), MessageCode.UnbufferedChunkAlignment, chunk, Internal.Unbuffered.Alignment);
        }
        switch (config.Read)
        {
            case SharedRead { MaxRam: <= 0 }:
                throw Texts.Error(m => new ArgumentException(m), MessageCode.SharedMaxRamPositive);
            case IsolatedRead isolated when isolated.Chunk <= 0 || isolated.Chunk > int.MaxValue / 2:
                throw Texts.Error(m => new ArgumentException(m), MessageCode.IsolatedChunkOutOfRange);
            case IsolatedRead isolated when isolated.Chunk > isolated.MaxRam:
                throw Texts.Error(m => new ArgumentException(m), MessageCode.IsolatedChunkTooBig);
            case null:
                throw Texts.Error(m => new ArgumentException(m), MessageCode.ReadRequired);
        }
    }
}
