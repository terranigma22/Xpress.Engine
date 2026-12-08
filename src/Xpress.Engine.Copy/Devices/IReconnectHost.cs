namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Lo que <see cref="ReconnectMonitor"/> necesita del núcleo. Los métodos marcados «bajo el
/// candado» se llaman con <see cref="Sync"/> cogido; el resto, sin él.
/// </summary>
internal interface IReconnectHost
{
    /// <summary>El candado del núcleo.</summary>
    Lock Sync { get; }

    /// <summary>Los destinos registrados ahora. Bajo el candado.</summary>
    IReadOnlyCollection<Target> RegisteredTargets { get; }

    /// <summary>El dispositivo se fue: su sesión sigue viva y su trabajo espera. Bajo el candado.</summary>
    void MarkDisconnected(Target target);

    /// <summary>Reengancha una sesión desconectada en una ruta. Bajo el candado.</summary>
    void Reattach(Target target, ITargetDriver driver, string how);

    /// <summary>Tras reenganchar: limpieza y despertar a quien tenga su trabajo. Sin el candado.</summary>
    void AfterReattach(Target target);

    /// <summary>Ajusta los watchers del explorador a los dispositivos que responden. Sin el candado.</summary>
    void WatchDevices(ISet<Target> alive);
}
