using Xpress.Engine.Copy;
using Xpress.Engine.Platform.RecycleBins;

namespace Xpress.Engine.Platform;

/// <summary>
/// La papelera del sistema, para mover con <see cref="SourceRemoval.Recycle"/>:
/// <code>CopyEngine.Create(services: new EngineServices { RecycleBin = RecycleBin.Default })</code>
/// </summary>
public static class RecycleBin
{
    /// <summary>La del sistema actual: Windows (papelera del Explorador), macOS (Papelera del Finder) o Linux (freedesktop).</summary>
    public static IRecycleBin Default { get; } =
        OperatingSystem.IsWindows() ? new WindowsRecycleBin()
        : OperatingSystem.IsMacOS() ? new MacRecycleBin()
        : new FreedesktopRecycleBin();
}
