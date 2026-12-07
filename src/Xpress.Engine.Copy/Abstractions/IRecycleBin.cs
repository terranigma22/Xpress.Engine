namespace Xpress.Engine.Copy;

/// <summary>
/// La papelera del sistema, para mover con <see cref="SourceRemoval.Recycle"/>. Es código de cada
/// sistema, así que el núcleo no trae ninguna: la enchufa el cliente (<see cref="EngineServices.RecycleBin"/>).
/// </summary>
public interface IRecycleBin
{
    /// <summary>Manda a la papelera un fichero o una carpeta vacía. Lanza si no puede (no borra a cambio).</summary>
    void Recycle(string path);
}
