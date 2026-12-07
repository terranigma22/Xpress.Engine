using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Las entregas de un destino y los contadores que salen de ellas. Es el único sitio que sabe
/// cuántos ficheros y bytes hay en el dispositivo: entregar, reemplazar, borrar, mover y restaurar
/// pasan por aquí, así las cuentas no se descuadran entre sí.
/// <para>Todo se toca bajo <see cref="CopyEngine.Sync"/>.</para>
/// </summary>
internal sealed class TargetDeliveries
{
    private readonly Dictionary<string, DeliveredFile> _byPath = new(Planner.PathComparer);

    /// <summary>
    /// Lo entregado en la sesión que ya no está en el dispositivo. No cuenta en el dispositivo, pero
    /// si vuelve a copiarse es una recopia: una ruta nunca se cobra dos veces en la sesión.
    /// </summary>
    private readonly Dictionary<string, DeliveredFile> _forgotten = new(Planner.PathComparer);

    /// <summary>Lo entregado que sigue en el dispositivo, cada ruta una sola vez.</summary>
    public IReadOnlyCollection<DeliveredFile> All => _byPath.Values;

    /// <summary>Las rutas entregadas, sin copiar los registros (para pintar un listado).</summary>
    public IEnumerable<string> Paths => _byPath.Keys;

    public int Count => _byPath.Count;

    /// <summary>¿Esa ruta del destino ya se entregó en la sesión? Una ruta cuenta como una sola entrega.</summary>
    public bool Contains(string relative) => _byPath.ContainsKey(relative);

    /// <summary>¿Esa ruta se entregó en la sesión, siga o no en el dispositivo? Volver a copiarla es una recopia.</summary>
    public bool WasDelivered(string relative) => _byPath.ContainsKey(relative) || _forgotten.ContainsKey(relative);

    /// <summary>Lo que hay en el dispositivo más lo que falta por copiar.</summary>
    public long TotalBytes { get; private set; }

    /// <summary>Lo que hay ahora en el dispositivo.</summary>
    public long CompletedBytes { get; private set; }

    /// <summary>Ficheros contados en <see cref="TotalBytes"/>: presentes más pendientes.</summary>
    public int FilesTotal { get; private set; }

    /// <summary>Ficheros que hay en el dispositivo.</summary>
    public int FilesDone { get; private set; }

    /// <summary>Algunos ficheros ya completados (ruta y tamaño), como prueba al reconocer el dispositivo.</summary>
    public List<(string Relative, long Length)> Sample { get; } = [];

    /// <summary>Cuenta (+1) o quita (−1) un fichero nuevo que entra o sale de la cola.</summary>
    public void Plan(int sign, long length)
    {
        FilesTotal += sign;
        TotalBytes += sign * length;
    }

    /// <summary>Un fichero nuevo terminó: pasa a contar como presente en el dispositivo.</summary>
    public void Complete(long length)
    {
        CompletedBytes += length;
        FilesDone++;
    }

    /// <summary>
    /// Anota una entrega: nueva, o una copia más de una ruta ya entregada. Un reemplazo no suma un
    /// fichero, pero ajusta los bytes a lo que hay ahora en el dispositivo. Devuelve si la ruta
    /// entra ahora en el dispositivo (no estaba contada): quien llama decide cómo se cuenta.
    /// </summary>
    public bool Record(string relative, SourceFile file, DateTime now)
    {
        if (_byPath.TryGetValue(relative, out var previous))
        {
            var delta = file.Length - previous.Length;
            CompletedBytes += delta;
            TotalBytes += delta;
            _byPath[relative] = Again(previous, file, now);
            return false;
        }
        // Se entregó, se borró y vuelve: conserva su historia (una copia más), pero vuelve a estar.
        _byPath[relative] = _forgotten.Remove(relative, out var gone)
            ? Again(gone, file, now)
            : new DeliveredFile(relative, file.FullPath, file.Length, file.LastWriteUtc, now, now, 1);
        return true;
    }

    private static DeliveredFile Again(DeliveredFile previous, SourceFile file, DateTime now) => previous with
    {
        SourcePath = file.FullPath,
        Length = file.Length,
        SourceLastWriteUtc = file.LastWriteUtc,
        LastCopiedUtc = now,
        Copies = previous.Copies + 1,
    };

    /// <summary>Una ruta que entra en el dispositivo sin haberse planificado como nueva (recopia de algo olvidado).</summary>
    public void Arrive(long length)
    {
        Plan(+1, length);
        Complete(length);
    }

    /// <summary>
    /// Un fichero ya no está en el dispositivo: deja de contar. Si vuelve a copiarse, contará otra
    /// vez, pero solo una. Devuelve si estaba entregado.
    /// </summary>
    public bool Forget(string relative)
    {
        if (!_byPath.Remove(relative, out var gone)) return false;
        _forgotten[relative] = gone;
        FilesDone = Math.Max(0, FilesDone - 1);
        FilesTotal = Math.Max(0, FilesTotal - 1);
        CompletedBytes = Math.Max(0, CompletedBytes - gone.Length);
        TotalBytes = Math.Max(0, TotalBytes - gone.Length);
        Sample.RemoveAll(s => Planner.PathComparer.Equals(s.Relative, relative));
        return true;
    }

    /// <summary>Una entrega movida conserva su registro, con la ruta nueva.</summary>
    public void Move(string from, string to)
    {
        if (_byPath.Remove(from, out var moved)) _byPath[to] = moved with { RelativePath = to };
        else if (_forgotten.Remove(from, out var gone)) _forgotten[to] = gone with { RelativePath = to };
    }

    /// <summary>Una carpeta renombrada: todo lo entregado dentro sigue contando, en su ruta nueva.</summary>
    public void RenamePrefix(string from, string to, StringComparison pathCase)
    {
        foreach (var key in _byPath.Keys.Concat(_forgotten.Keys).ToList())
        {
            if (!(Planner.PathComparer.Equals(key, from) || key.StartsWith(from + Path.DirectorySeparatorChar, pathCase))) continue;
            Move(key, to + key[from.Length..]);
        }
    }

    /// <summary>Restaura una entrega del diario al reabrir el engine: vuelve a contar como presente.</summary>
    public void Restore(DeliveredFile delivered)
    {
        if (!_byPath.TryAdd(delivered.RelativePath, delivered)) return;
        _forgotten.Remove(delivered.RelativePath);
        FilesDone++;
        FilesTotal++;
        CompletedBytes += delivered.Length;
        TotalBytes += delivered.Length;
        Sample.Add((delivered.RelativePath, delivered.Length));
    }

    /// <summary>La muestra de prueba no crece sin límite.</summary>
    public void TrimSample(int max = 20)
    {
        if (Sample.Count > max) Sample.RemoveRange(0, Sample.Count - max);
    }
}
