using System.Text.Json;

namespace Xpress.Engine.Index.Places;

/// <summary>Un sitio, como se guarda.</summary>
/// <param name="Mark">El disco en el que se conoció.</param>
internal sealed record SavedPlace(Guid Id, string Path, VolumeMark? Mark);

/// <summary>Los sitios del índice, en un fichero, y dónde va lo leído de cada uno.</summary>
internal sealed class PlaceList(string folder)
{
    private readonly string _file = Path.Combine(folder, "places.json");

    public string NamesOf(Guid id) => Path.Combine(folder, $"{id:N}.names");

    /// <summary>Hasta dónde está al día un sitio (<see cref="PlaceInfo.Stamp"/>); null si no se sabe.</summary>
    public string? StampOf(Guid id)
    {
        try
        {
            return File.Exists(StampFile(id)) ? File.ReadAllText(StampFile(id)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Se escribe después de los nombres: un apagón entre medias repite cambios, pero no se salta ninguno.</summary>
    public void WriteStamp(Guid id, string stamp)
    {
        var temp = StampFile(id) + ".tmp";
        File.WriteAllText(temp, stamp);
        File.Move(temp, StampFile(id), overwrite: true);
    }

    private string StampFile(Guid id) => Path.Combine(folder, $"{id:N}.stamp");

    /// <summary>Un fichero roto no impide arrancar.</summary>
    public IReadOnlyList<SavedPlace> Read()
    {
        try
        {
            return File.Exists(_file) ? JsonSerializer.Deserialize<List<SavedPlace>>(File.ReadAllBytes(_file)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <summary>Entero o nada: un apagón deja el de antes.</summary>
    public void Write(IEnumerable<SavedPlace> places)
    {
        Directory.CreateDirectory(folder);
        var temp = _file + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(places.ToList()));
        File.Move(temp, _file, overwrite: true);
    }

    public void Forget(Guid id)
    {
        try
        {
            File.Delete(NamesOf(id));
            File.Delete(StampFile(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // se queda un fichero que nadie usa
    }
}
