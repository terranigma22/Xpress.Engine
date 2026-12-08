namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Lo que el engine sabe de los parciales: su extensión y cómo pide abrir uno al driver del destino.
/// Todo fichero se escribe en <c>nombre.xpart</c> y solo se renombra cuando está completo y verificado.
/// </summary>
internal static class PartFiles
{
    public const string Extension = ".xpart";

    /// <summary>Una ruta relativa como la recibe un driver: con <c>/</c>.</summary>
    public static string Normalize(string relative) => relative.Replace('\\', '/');

    /// <summary>La ruta de un fichero de destino relativa a la raíz de su destino, con <c>/</c>.</summary>
    public static string RelativePath(Transfer t) => Normalize(Path.GetRelativePath(t.Target.Root, t.DestinationPath));

    /// <summary>
    /// Abre el parcial de <paramref name="t"/> en su driver. Nunca se crea la raíz del destino: si no
    /// existe, el dispositivo no está (desconexión).
    /// </summary>
    public static ITargetPart Open(Transfer t, Action<string>? abandoned)
    {
        var target = t.Target;
        if (!target.RootExists) throw new ReasonIOException(ReasonCode.TargetUnavailable, target.Root);
        // Los pequeños, con caché aunque el destino escriba sin ella (como la suite): sin caché cada uno
        // pagaba abrir alineado, rellenar a 4 KB y volver a abrir para recortar. Se asegura igual al final.
        var mode = target.WriteMode == WriteMode.Unbuffered && IsSmall(t) ? WriteMode.Buffered : target.WriteMode;
        return target.Driver.OpenPart(
            new TargetPartRequest(RelativePath(t), t.File.Length, t.File.LastWriteUtc, mode, target.Config.Verify),
            abandoned);
    }

    /// <summary>Es un fichero pequeño para su destino (<see cref="TargetConfig.SmallFileLimit"/>).</summary>
    public static bool IsSmall(Transfer t) => t.File.Length <= t.Target.Config.SmallFileLimit;
}
