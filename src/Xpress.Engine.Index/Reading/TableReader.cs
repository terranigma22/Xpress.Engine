using System.Buffers.Binary;
using Xpress.Engine.Index.Names;

namespace Xpress.Engine.Index.Reading;

/// <summary>
/// Hace el índice de un disco con su tabla de nombres, que llega seguida y en cualquier orden. Quien la lee no decide nada: aquí se ordena, cada
/// entrada detrás de su carpeta, y se deja fuera lo que no entra.
/// </summary>
/// <remarks>
/// Todo en little-endian. Empieza con <see cref="_magic"/>. De cada nombre: su número (u32), el de su carpeta (u32), sus atributos de Windows (u32), lo
/// que ocupa (i64), cuándo cambió en tics de UTC (i64), los bytes del nombre (u16) y el nombre en UTF-8. Acaba con el número <see cref="_end"/> y
/// cuántos nombres iban (u32): sin él, se cortó.
/// </remarks>
internal sealed class TableReader
{
    private const uint _magic = 0x31544E58;   // XNT1
    private const uint _end = uint.MaxValue;
    /// <summary>El número que tiene la raíz en NTFS.</summary>
    private const uint _root = 5;
    private const int _headLength = 30;
    private const int _bufferLength = 1 << 20;
    private const int _none = -1;

    private readonly NameBatch _names = new();
    /// <summary>De cada carpeta, por su número, su primer hijo; de cada entrada, el siguiente de su misma carpeta.</summary>
    private readonly Dictionary<uint, int> _firstChild = [];
    private readonly List<int> _nextChild = [];
    private readonly List<uint> _records = [];
    private uint _count;

    private TableReader() { }

    /// <param name="root">La raíz del disco.</param>
    /// <exception cref="InvalidDataException">No es una tabla, o llegó cortada.</exception>
    public static async Task<NameStore> ReadAsync(Stream table, string root, CancellationToken cancel)
    {
        var reader = new TableReader();
        await reader.TakeAsync(table, cancel).ConfigureAwait(false);
        return reader.Build(root);
    }

    private async Task TakeAsync(Stream table, CancellationToken cancel)
    {
        var buffer = new byte[_bufferLength];
        var (used, isStarted) = (0, false);
        while (true)
        {
            var got = await table.ReadAsync(buffer.AsMemory(used), cancel).ConfigureAwait(false);
            if (got == 0)
            {
                throw new InvalidDataException("The table was cut.");
            }

            used += got;
            var at = 0;
            if (!isStarted)
            {
                if (used < sizeof(uint))
                {
                    continue;
                }

                isStarted = BinaryPrimitives.ReadUInt32LittleEndian(buffer) == _magic ? true : throw new InvalidDataException("Not a table.");
                at = sizeof(uint);
            }

            if (TakeWhole(buffer.AsSpan(0, used), ref at))
            {
                return;
            }

            buffer.AsSpan(at, used - at).CopyTo(buffer);
            used -= at;
        }
    }

    /// <summary>Los nombres enteros que haya. True si llegó el final.</summary>
    private bool TakeWhole(ReadOnlySpan<byte> buffer, ref int at)
    {
        while (buffer.Length - at >= 2 * sizeof(uint))
        {
            var one = buffer[at..];
            var record = BinaryPrimitives.ReadUInt32LittleEndian(one);
            var parent = BinaryPrimitives.ReadUInt32LittleEndian(one[4..]);
            if (record == _end)
            {
                return parent == _count ? true : throw new InvalidDataException("The table lacks names.");
            }

            if (one.Length < _headLength || one.Length < _headLength + BinaryPrimitives.ReadUInt16LittleEndian(one[28..]))
            {
                return false;
            }

            var length = BinaryPrimitives.ReadUInt16LittleEndian(one[28..]);
            Add(record, parent, (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(one[8..]), BinaryPrimitives.ReadInt64LittleEndian(one[12..]),
                BinaryPrimitives.ReadInt64LittleEndian(one[20..]), one.Slice(_headLength, length));
            _count++;
            at += _headLength + length;
        }

        return false;
    }

    /// <summary>De una carpeta que no entra no se guarda nada: lo que lleva dentro se queda sin nadie que lo encuentre.</summary>
    private void Add(uint record, uint parent, FileAttributes attributes, long bytes, long modified, ReadOnlySpan<byte> name)
    {
        var isFolder = (attributes & FileAttributes.Directory) != 0;
        if (name.IsEmpty || record == _root || Skipped.IsMarked(attributes, isFolder) || Skipped.IsName(name))
        {
            return;
        }

        var index = _records.Count;
        _names.Add(name, isFolder, bytes, modified);
        _records.Add(record);
        _nextChild.Add(_firstChild.TryGetValue(parent, out var first) ? first : _none);
        _firstChild[parent] = index;
    }

    private NameStore Build(string root)
    {
        var store = new NameStore();
        var skipped = Skipped.Folders();
        var folders = new Queue<(uint Record, int Id, string? Path)>([(_root, NameStore.Root, root)]);
        var (inside, records) = (new NameBatch(), new List<uint>());
        lock (store.Sync)
        {
            while (folders.TryDequeue(out var folder))
            {
                // Se saca: una tabla estropeada, con una carpeta dentro de sí misma, no da vueltas para siempre.
                if (!_firstChild.Remove(folder.Record, out var child))
                {
                    continue;
                }

                inside.Clear();
                records.Clear();
                for (; child != _none; child = _nextChild[child])
                {
                    var item = _names.Items[child];
                    inside.Add(_names.Name(item), item.Kind == EntryKind.Folder, item.Bytes, item.Modified);
                    records.Add(_records[child]);
                }

                var first = store.Add(folder.Id, inside);
                for (var i = 0; i < records.Count; i++)
                {
                    if (inside.Items[i].Kind != EntryKind.Folder)
                    {
                        continue;
                    }

                    // La ruta solo se lleva donde aún puede aparecer algo en lo que no se entra; en lo demás, sobra.
                    var path = folder.Path is null ? null : Path.Combine(folder.Path, inside.Text(inside.Items[i]));
                    if (path is null || !skipped.Contains(path))
                    {
                        folders.Enqueue((records[i], first + i, path is not null && skipped.Any(s => Places.Folders.IsInside(s, path)) ? path : null));
                    }
                }
            }
        }

        return store;
    }
}
