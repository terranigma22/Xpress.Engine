namespace Xpress.Engine.Copy.Tests;

/// <summary>Carpeta temporal real que se borra al terminar el test.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(string? name = null)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xcopy-tests",
            $"{name ?? "dir"}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Sub(string relative)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(full);
        return full;
    }

    /// <summary>Crea un fichero con contenido pseudoaleatorio reproducible.</summary>
    public string File(string relative, long size, int seed = 1)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        var random = new Random(seed);
        var buffer = new byte[1024 * 1024];
        using var stream = System.IO.File.Create(full);
        for (long written = 0; written < size;)
        {
            var n = (int)Math.Min(buffer.Length, size - written);
            random.NextBytes(buffer.AsSpan(0, n));
            stream.Write(buffer, 0, n);
            written += n;
        }
        return full;
    }

    public void Dispose()
    {
        // Windows puede retener un fichero recién borrado un instante («borrado pendiente»): se reintenta.
        for (var attempt = 0; attempt < 20 && Directory.Exists(Path); attempt++)
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }
}

internal static class Assertions
{
    /// <summary>Comprueba que cada fichero del origen está en el destino, byte a byte.</summary>
    public static void SameTree(string sourceRoot, string destinationRoot)
    {
        var sourceFiles = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(sourceRoot, f)).Order().ToList();
        var destinationFiles = Directory.EnumerateFiles(destinationRoot, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(destinationRoot, f)).Order().ToList();

        Assert.Equal(sourceFiles, destinationFiles);
        foreach (var relative in sourceFiles)
            SameFile(Path.Combine(sourceRoot, relative), Path.Combine(destinationRoot, relative));
    }

    public static void SameFile(string expected, string actual)
    {
        Assert.True(File.Exists(actual), $"No existe {actual}");
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
    }

    public static void NoPartials(string root) =>
        Assert.Empty(Directory.EnumerateFiles(root, "*.xpart", SearchOption.AllDirectories));
}
