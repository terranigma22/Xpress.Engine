using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Destinos: añadirlos, normalizar su raíz y validar su configuración.</summary>
public sealed partial class CopyEngine
{
    /// <summary>
    /// Registra una carpeta como destino, con el driver de serie (<see cref="FileSystemTargetDriver"/>).
    /// Si es un dispositivo desconectado que vuelve (su marca, o su identidad y sus ficheros), lo reengancha.
    /// </summary>
    public Target AddTarget(string root, TargetConfig? config = null, DeviceIdentity? identity = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = NormalizeRoot(root);
        if (!Directory.Exists(full)) throw Texts.Error(m => new DirectoryNotFoundException(m), MessageCode.TargetNotFound, root);
        return AddTarget(new FileSystemTargetDriver(full), config, identity);
    }

    /// <summary>
    /// Registra un destino que se escribe con <paramref name="driver"/> (un teléfono, otro PC…). Las
    /// mismas reglas que con una carpeta: su raíz tiene que estar, nunca se crea, y si es un dispositivo
    /// desconectado que vuelve, se reengancha y desde entonces se escribe por este driver. Lo que la
    /// configuración pide y el driver no sabe hacer se rechaza aquí (<see cref="TargetDriverCapabilities"/>).
    /// </summary>
    public Target AddTarget(ITargetDriver driver, TargetConfig? config = null, DeviceIdentity? identity = null)
    {
        ArgumentNullException.ThrowIfNull(driver);
        ArgumentException.ThrowIfNullOrWhiteSpace(driver.Root);
        ArgumentNullException.ThrowIfNull(driver.Capabilities);
        var full = driver.Root;
        if (!driver.RootExists()) throw Texts.Error(m => new DirectoryNotFoundException(m), MessageCode.TargetNotFound, full);
        identity ??= DeviceIdentity.Empty;
        var marker = driver.ReadMarker();

        Target? reattached = null;
        Target created;
        lock (Sync)
        {
            // 1. La marca de sesión manda: es ese dispositivo, con certeza.
            var owner = marker is Guid id ? _state.Targets.FirstOrDefault(t => t.SessionId == id) : null;
            if (owner is { IsConnected: false })
            {
                Reattach(owner, driver, "marca");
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
                    ? _state.Targets.Where(t => !t.IsConnected && t.Identity.Matches(identity) && ReconnectMonitor.HasEvidence(t, driver)).ToList()
                    : [];
                if (candidates.Count == 1)
                {
                    Reattach(candidates[0], driver, "identidad");
                    reattached = candidates[0];
                }
                else
                {
                    config ??= new TargetConfig();
                    Validate(config, driver.Capabilities);
                    created = new Target(this, _state.NextTargetId(), driver, config, identity);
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

    /// <summary>
    /// Que el modo de escritura de <paramref name="config"/> sea posible con su trozo y con lo que
    /// sabe hacer el driver.
    /// </summary>
    internal void ValidateWriteMode(TargetConfig config, TargetDriverCapabilities capabilities)
    {
        if (config.WriteMode != WriteMode.Unbuffered) return;
        if (!capabilities.Unbuffered)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.DriverNoUnbuffered);
        // Sin caché, cada escritura empieza en un múltiplo del trozo: el trozo tiene que estar alineado.
        var chunk = config.Read is IsolatedRead own ? own.Chunk : Options.SharedChunk;
        if (chunk % Internal.Unbuffered.Alignment != 0)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.UnbufferedChunkAlignment, chunk, Internal.Unbuffered.Alignment);
    }

    /// <summary>Tope de <see cref="TargetConfig.SmallFileWriters"/>.</summary>
    public const int MaxSmallFileWriters = 16;

    private void Validate(TargetConfig config, TargetDriverCapabilities capabilities)
    {
        // Lo que el engine siempre necesita del driver: escribir a trozos en un parcial y renombrarlo.
        if (!capabilities.WritesInChunks)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.DriverNoChunks);
        if (!capabilities.Renames)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.DriverCannotRename);
        ValidateWriteMode(config, capabilities);
        if (config.SmallFileWriters is < 1 or > MaxSmallFileWriters)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.SmallFileWritersOutOfRange);
        // Un aislado copia siempre en orden, de uno en uno: nunca se le cambia en silencio.
        if (config.Read is IsolatedRead && config.SmallFileWriters != 1)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.IsolatedSmallFileWriters);
        if (config.SmallFileWriters > 1 && !capabilities.ManyOpenFiles)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.DriverOneFileAtATime);
        if (config.SmallFileLimit <= 0)
            throw Texts.Error(m => new ArgumentException(m), MessageCode.SmallFileLimitOutOfRange);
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
