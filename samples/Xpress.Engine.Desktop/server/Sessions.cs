using Xpress.Engine.Copy;

namespace Xpress.Engine.Server;

/// <summary>Resumen de una sesión sin terminar o guardada, para enseñarla.</summary>
public sealed record SessionView(string? Name, DateTime SavedAt, IReadOnlyList<SessionDeviceView> Devices, int Files, long Bytes);

public sealed record SessionDeviceView(string Root, string Name, int Files, long Bytes);

/// <summary>
/// La copia sin terminar de la vez anterior (apagón, cierre) y las sesiones guardadas con nombre,
/// como las del Copier. El diario lo escribe el engine en <c>session.json</c>; al arrancar, el de la
/// vez anterior pasa a <c>recovery.json</c> hasta que el operador decide: continuar, guardarlo con
/// un nombre o descartarlo.
/// </summary>
public sealed class Sessions
{
    private static readonly char[] Invalid = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
    private readonly Lock _sync = new();

    public Sessions(string dataDir)
    {
        JournalPath = Path.Combine(dataDir, "session.json");
        RecoveryPath = Path.Combine(dataDir, "recovery.json");
        SavedDir = Path.Combine(dataDir, "sesiones");
    }

    /// <summary>El diario del engine de esta ejecución.</summary>
    public string JournalPath { get; }
    public string RecoveryPath { get; }
    public string SavedDir { get; }

    /// <summary>
    /// Antes de crear el engine: el diario que dejó la vez anterior pasa a ser lo que se puede
    /// recuperar. Si aún había otro sin decidir, ese se guarda con nombre: nunca se pierde nada.
    /// </summary>
    public void TakePrevious()
    {
        try
        {
            if (JournalSession.Read(JournalPath) is null) { File.Delete(JournalPath); return; }
            if (JournalSession.Read(RecoveryPath) is { } older)
            {
                Directory.CreateDirectory(SavedDir);
                var name = Unique($"Sin terminar {older.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd h.mm tt", System.Globalization.CultureInfo.InvariantCulture)}");
                File.Move(RecoveryPath, PathOf(name));
            }
            File.Move(JournalPath, RecoveryPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Si no se puede mover, el engine lo sobrescribirá: no impide arrancar.
        }
    }

    public JournalSession? Recovery()
    {
        lock (_sync) return JournalSession.Read(RecoveryPath);
    }

    public void DiscardRecovery()
    {
        lock (_sync) File.Delete(RecoveryPath);
    }

    /// <summary>Guarda lo pendiente de la vez anterior con un nombre. Devuelve el error o null.</summary>
    public string? SaveRecovery(string? name, bool replace)
    {
        var error = Validate(ref name);
        if (error is not null) return error;
        lock (_sync)
        {
            if (!File.Exists(RecoveryPath)) return "No hay ninguna copia sin terminar.";
            var path = PathOf(name!);
            if (File.Exists(path) && !replace) return "exists";
            Directory.CreateDirectory(SavedDir);
            File.Move(RecoveryPath, path, overwrite: true);
            return null;
        }
    }

    public IReadOnlyList<(string Name, JournalSession Session)> Saved()
    {
        lock (_sync)
        {
            if (!Directory.Exists(SavedDir)) return [];
            return [.. Directory.EnumerateFiles(SavedDir, "*.json")
                .Select(f => (Name: Path.GetFileNameWithoutExtension(f), Session: JournalSession.Read(f)))
                .Where(s => s.Session is not null)
                .Select(s => (s.Name, s.Session!))
                .OrderByDescending(s => s.Item2.SavedUtc)];
        }
    }

    public JournalSession? Load(string name)
    {
        if (Validate(ref name!) is not null) return null;
        lock (_sync) return JournalSession.Read(PathOf(name));
    }

    public bool Delete(string name)
    {
        if (Validate(ref name!) is not null) return false;
        lock (_sync)
        {
            var path = PathOf(name);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    private string PathOf(string name) => Path.Combine(SavedDir, name + ".json");

    private string Unique(string name)
    {
        var candidate = name;
        for (var i = 2; File.Exists(PathOf(candidate)); i++) candidate = $"{name} ({i})";
        return candidate;
    }

    /// <summary>Un nombre que sirve de nombre de fichero en Windows, macOS y Linux.</summary>
    private static string? Validate(ref string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return "Escribe un nombre para la sesión.";
        if (name.Length > 80) return "El nombre es demasiado largo (máximo 80 caracteres).";
        if (name.IndexOfAny(Invalid) >= 0 || name.Any(char.IsControl))
            return "El nombre no puede llevar \\ / : * ? \" < > |";
        if (name.EndsWith('.') || name is "." or "..") return "El nombre no puede terminar en punto.";
        return null;
    }
}
