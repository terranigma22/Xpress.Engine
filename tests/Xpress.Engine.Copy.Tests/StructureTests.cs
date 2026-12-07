namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Dónde queda en el destino lo que se tira, modo a modo. Es la tabla del Copier de la suite
/// (FileMetadata._GetPathToWrite), validada por el usuario. Una carpeta temporal hace de disco "E:".
/// </summary>
public sealed class StructureTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Lo que se tira en cada caso (rutas dentro del disco de origen "E:").
    private const string Folder = "Peliculas/Accion/Saga";        // 1. una carpeta (con 2001/x.mkv)
    private const string File = "Peliculas/Accion/x.mkv";          // 2. un fichero suelto
    private const string RootFolder = "Saga";                     // 3. una carpeta de la raíz (con 2001/x.mkv)
    private const string RootFile = "x.mkv";                      // 4. un fichero de la raíz

    public static TheoryData<string, string, string, bool, string> Table() => new()
    {
        // modo,          lo que se tira, carpeta personalizada, clic derecho, dónde queda
        { "Preserve",     Folder,     "", false, "Peliculas/Accion/Saga/2001/x.mkv" },
        { "Preserve",     File,       "", false, "Peliculas/Accion/x.mkv" },
        { "Preserve",     RootFolder, "", false, "Saga/2001/x.mkv" },
        { "Preserve",     RootFile,   "", false, "x.mkv" },

        { "KeepFolder",   Folder,     "", false, "Saga/2001/x.mkv" },
        { "KeepFolder",   File,       "", false, "Accion/x.mkv" },
        { "KeepFolder",   RootFolder, "", false, "Saga/2001/x.mkv" },
        { "KeepFolder",   RootFile,   "", false, "x.mkv" },

        { "OnlyFiles",    Folder,     "", false, "x.mkv" },
        { "OnlyFiles",    File,       "", false, "x.mkv" },
        { "OnlyFiles",    RootFolder, "", false, "x.mkv" },
        { "OnlyFiles",    RootFile,   "", false, "x.mkv" },

        { "CustomFolder", Folder,     "Xpress_Copy", false, "Xpress_Copy/Saga/2001/x.mkv" },
        { "CustomFolder", File,       "Xpress_Copy", false, "Xpress_Copy/Accion/x.mkv" },
        { "CustomFolder", RootFolder, "Xpress_Copy", false, "Xpress_Copy/Saga/2001/x.mkv" },
        { "CustomFolder", RootFile,   "Xpress_Copy", false, "Xpress_Copy/x.mkv" },

        { "NoStructure",  Folder,     "", false, "Saga/2001/x.mkv" },
        { "NoStructure",  File,       "", false, "x.mkv" },
        { "NoStructure",  RootFolder, "", false, "Saga/2001/x.mkv" },
        { "NoStructure",  RootFile,   "", false, "x.mkv" },

        { "TopFolder",    Folder,     "", false, "Accion/Saga/2001/x.mkv" },
        { "TopFolder",    File,       "", false, "Peliculas/Accion/x.mkv" },
        { "TopFolder",    RootFolder, "", false, "Saga/2001/x.mkv" },
        { "TopFolder",    RootFile,   "", false, "x.mkv" },

        // Clic derecho: fuerza «Ficheros» sea cual sea el modo...
        { "Preserve",     Folder,     "", true, "x.mkv" },
        { "KeepFolder",   File,       "", true, "x.mkv" },
        { "TopFolder",    Folder,     "", true, "x.mkv" },
        { "NoStructure",  RootFolder, "", true, "x.mkv" },
        // ...pero respeta la Carpeta personalizada.
        { "CustomFolder", Folder,     "Xpress_Copy", true, "Xpress_Copy/x.mkv" },
        { "CustomFolder", File,       "Xpress_Copy", true, "Xpress_Copy/x.mkv" },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public async Task What_you_throw_lands_where_the_Copier_puts_it(string mode, string thrown, string custom, bool onlyFiles, string expected)
    {
        using var disk = new TempDir("E");
        using var dst = new TempDir("F");
        disk.File("Peliculas/Accion/Saga/2001/x.mkv", 1000, seed: 1);
        disk.File("Peliculas/Accion/x.mkv", 1000, seed: 2);
        disk.File("Saga/2001/x.mkv", 1000, seed: 3);
        disk.File("x.mkv", 1000, seed: 4);

        // La carpeta temporal es la raíz del disco "E:".
        await using var engine = CopyEngine.Create(null, new EngineServices { VolumeResolver = new FakeVolumes(_ => disk.Path) });
        var structure = new Structure(Enum.Parse<StructureMode>(mode), custom.Length > 0 ? custom : null);
        var options = new CopyOptions { Structure = structure, OnlyFiles = onlyFiles };

        var result = await engine.Copy([Path.Combine(disk.Path, thrown)], [engine.AddTarget(dst.Path)], options)
            .Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Completed);
        var landed = Directory.EnumerateFiles(dst.Path, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(dst.Path, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith(".xpress", StringComparison.Ordinal))
            .ToList();
        Assert.Equal([expected], landed);
    }

    [Fact]
    public async Task Each_target_can_have_its_own_structure_in_the_same_throw()
    {
        using var disk = new TempDir("E");
        using var hdd = new TempDir("hdd");
        using var memory = new TempDir("mem");
        using var cell = new TempDir("cell");
        disk.File("Peliculas/Accion/Saga/2001/x.mkv", 1000, seed: 1);

        await using var engine = CopyEngine.Create(null, new EngineServices { VolumeResolver = new FakeVolumes(_ => disk.Path) });
        var tHdd = engine.AddTarget(hdd.Path);
        var tMemory = engine.AddTarget(memory.Path);
        var tCell = engine.AddTarget(cell.Path);
        // Como el Copier: discos con Estructura, memorias con Carpetas, celulares con Carpeta personalizada.
        var options = new CopyOptions
        {
            StructureOf = t => t == tHdd ? Structure.Preserve : t == tMemory ? Structure.KeepFolder : Structure.Custom("Xpress_Copy"),
        };

        await engine.Copy([Path.Combine(disk.Path, Folder)], [tHdd, tMemory, tCell], options).Completion.WaitAsync(Timeout, Ct);

        Assert.True(System.IO.File.Exists(Path.Combine(hdd.Path, "Peliculas", "Accion", "Saga", "2001", "x.mkv")));
        Assert.True(System.IO.File.Exists(Path.Combine(memory.Path, "Saga", "2001", "x.mkv")));
        Assert.True(System.IO.File.Exists(Path.Combine(cell.Path, "Xpress_Copy", "Saga", "2001", "x.mkv")));
    }

    [Fact]
    public async Task Two_files_with_the_same_name_never_overwrite_each_other()
    {
        using var disk = new TempDir("E");
        using var dst = new TempDir("F");
        disk.File("Show/T01/E01.mkv", 1000, seed: 1);
        disk.File("Show/T02/E01.mkv", 2000, seed: 2);

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var result = await engine.Copy([Path.Combine(disk.Path, "Show")], [engine.AddTarget(dst.Path)],
            new CopyOptions { OnlyFiles = true }).Completion.WaitAsync(Timeout, Ct);

        // En el Copier ganaría el último; aquí se copia uno y el otro se omite con aviso.
        Assert.Equal(1, result.Completed);
        Assert.Equal(1, result.Skipped);
        Assert.True(System.IO.File.Exists(Path.Combine(dst.Path, "E01.mkv")));
    }

    [Fact]
    public async Task Delivered_files_are_recorded_by_their_path_in_the_target()
    {
        using var disk = new TempDir("E");
        using var dst = new TempDir("F");
        disk.File("Peliculas/Accion/Saga/2001/x.mkv", 1000, seed: 1);

        await using var engine = CopyEngine.Create(null, new EngineServices { VolumeResolver = new FakeVolumes(_ => disk.Path) });
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([Path.Combine(disk.Path, Folder)], [target], new CopyOptions { Structure = Structure.TopFolder })
            .Completion.WaitAsync(Timeout, Ct);

        var delivered = Assert.Single(target.GetDelivered());
        Assert.Equal(Path.Combine("Accion", "Saga", "2001", "x.mkv"), delivered.RelativePath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("/abs")]
    [InlineData("../fuera")]
    public void A_bad_custom_folder_name_is_rejected(string folder) =>
        Assert.Throws<ArgumentException>(() => Structure.Custom(folder));

    [Fact]
    public void A_custom_folder_can_have_subfolders() =>
        Assert.Equal(Path.Combine("Xpress_Copy", "Cliente"), Structure.Custom("Xpress_Copy\\Cliente").Folder);
}
