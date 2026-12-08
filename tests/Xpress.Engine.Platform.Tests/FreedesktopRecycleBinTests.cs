using Xpress.Engine.Platform.RecycleBins;

namespace Xpress.Engine.Platform.Tests;

/// <summary>La papelera de Linux en una carpeta temporal (vale en cualquier sistema: solo mueve y escribe fichas).</summary>
public sealed class FreedesktopRecycleBinTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xplatform-tests", Guid.NewGuid().ToString("N"));
    private string Trash => Path.Combine(_root, "Trash");

    public FreedesktopRecycleBinTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temporal */ }
    }

    [Fact]
    public void A_file_goes_to_files_with_its_trashinfo()
    {
        var file = Path.Combine(_root, "mi fichero.txt");
        File.WriteAllText(file, "hola");

        new FreedesktopRecycleBin(Trash).Recycle(file);

        Assert.False(File.Exists(file));
        Assert.Equal("hola", File.ReadAllText(Path.Combine(Trash, "files", "mi fichero.txt")));
        var info = File.ReadAllText(Path.Combine(Trash, "info", "mi fichero.txt.trashinfo"));
        Assert.StartsWith("[Trash Info]\n", info);
        // Como URL: todo escapado menos lo no reservado y «/» (en Windows también «:» y «\»).
        var escaped = string.Join('/', Path.GetFullPath(file).Split('/').Select(Uri.EscapeDataString));
        Assert.Contains("Path=" + escaped, info);
        Assert.Contains("DeletionDate=", info);
    }

    [Fact]
    public void Same_names_do_not_collide()
    {
        var bin = new FreedesktopRecycleBin(Trash);
        for (var i = 0; i < 2; i++)
        {
            var file = Path.Combine(_root, "a.bin");
            File.WriteAllText(file, i.ToString());
            bin.Recycle(file);
        }

        Assert.Equal("0", File.ReadAllText(Path.Combine(Trash, "files", "a.bin")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(Trash, "files", "a.2.bin")));
        Assert.True(File.Exists(Path.Combine(Trash, "info", "a.2.bin.trashinfo")));
    }

    [Fact]
    public void A_folder_goes_whole_and_a_missing_path_throws()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "carpeta")).FullName;
        var bin = new FreedesktopRecycleBin(Trash);

        bin.Recycle(folder);

        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(Path.Combine(Trash, "files", "carpeta")));
        Assert.Throws<FileNotFoundException>(() => bin.Recycle(folder));
        Assert.Single(Directory.GetFiles(Path.Combine(Trash, "info")));   // el fallo no deja ficha
    }
}
