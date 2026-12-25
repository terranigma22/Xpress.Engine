namespace Xpress.Engine.Copy.Tests.Scenarios;

/// <summary>Lo que un cliente deja escrito en un aparato, junto a su marca: viaja con él y nunca estropea ni frena la copia.</summary>
public sealed class DeviceNoteScenarios
{
    private const string _note = "{\"client\":\"Marta\",\n\"visits\":3}\n";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task CopyAsync(CopyEngine engine, CopyTarget target, string file) => engine.Copy([file], [target]).Completion.WaitAsync(_timeout, Ct);

    private static async Task<DeviceNote> NoteAsync(CopyEngine engine, string root, Func<DeviceNote, bool> until)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(_timeout);
        while (true)
        {
            if (await engine.Notes.ReadAsync(root) is { } note && until(note))
            {
                return note;
            }

            await Task.Delay(20, limit.Token);
        }
    }

    // A uno al que nunca se le copió no se le deja nada: la nota va con la marca, en su primer fichero.
    [Fact]
    public async Task It_goes_with_the_mark_and_another_engine_reads_it()
    {
        using var src = new TempDir("src");
        using var usb = new TempDir("usb");
        Guid? session;
        await using (var engine = CopyEngine.Create())
        {
            var target = await engine.AddTargetAsync(usb.Path);
            engine.Notes.Write(target, _note);
            await target.IsConnectedAsync();
            Assert.Empty(Directory.GetFileSystemEntries(usb.Path));
            await CopyAsync(engine, target, src.File("a.bin", 5_000));
            session = await target.SessionAsync();
        }

        await using var other = CopyEngine.Create();
        var read = await other.Notes.ReadAsync(usb.Path);
        Assert.Equal((session, _note), (read?.Session, read?.Text));
    }

    // Se cambia a mitad de la sesión y se conserva al empezar otra; cambiarla no rejuvenece la sesión.
    [Fact]
    public async Task It_changes_without_touching_the_session_and_stays_in_the_next_one()
    {
        using var src = new TempDir("src");
        using var usb = new TempDir("usb");
        var mark = Path.Combine(usb.Path, Paths.SessionMarker);
        await using var engine = CopyEngine.Create();
        var target = await engine.AddTargetAsync(usb.Path);
        await CopyAsync(engine, target, src.File("a.bin", 5_000));
        var started = DateTime.UtcNow.AddHours(-3);
        File.SetLastWriteTimeUtc(mark, started);

        engine.Notes.Write(target, _note);
        var note = await NoteAsync(engine, usb.Path, n => n.Text == _note);
        Assert.Equal(await target.SessionAsync(), note.Session);
        Assert.Equal(started, File.GetLastWriteTimeUtc(mark), TimeSpan.FromSeconds(2));

        var next = await target.ResetSessionAsync();
        Assert.Equal(_note, (await NoteAsync(engine, usb.Path, n => n.Session == next)).Text);
        engine.Notes.Write(target, "");
        await NoteAsync(engine, usb.Path, n => n.Text.Length == 0);
        Assert.Equal(["a.bin", Paths.SessionMarker], Directory.GetFiles(usb.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal).Reverse());
    }

    // Una sesión nueva mientras se escribe la nota: al final manda la sesión de ahora, siempre.
    [Fact]
    public async Task A_new_session_while_it_is_written_wins()
    {
        using var src = new TempDir("src");
        using var usb = new TempDir("usb");
        await using var engine = CopyEngine.Create();
        var target = await engine.AddTargetAsync(usb.Path);
        await CopyAsync(engine, target, src.File("a.bin", 5_000));
        for (var i = 0; i < 20; i++)
        {
            engine.Notes.Write(target, $"nota {i}");
            var session = await target.ResetSessionAsync();
            Assert.Equal($"nota {i}", (await NoteAsync(engine, usb.Path, n => n.Session == session && n.Text == $"nota {i}")).Text);
        }
    }

    // Alguien la está leyendo y Windows no la deja cambiar: se vuelve a intentar.
    [Fact]
    public async Task One_that_refuses_it_for_a_moment_gets_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Se hace con permisos de Unix; en Windows lo prueba la de arriba");
        using var src = new TempDir("src");
        using var usb = new TempDir("usb");
        await using var engine = CopyEngine.Create();
        var target = await engine.AddTargetAsync(usb.Path);
        await CopyAsync(engine, target, src.File("a.bin", 5_000));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(usb.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            engine.Notes.Write(target, _note);
            await Task.Delay(150, Ct);
            Assert.Equal("", (await engine.Notes.ReadAsync(usb.Path))?.Text);
            File.SetUnixFileMode(usb.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await NoteAsync(engine, usb.Path, n => n.Text == _note);
    }

    // Uno que no deja cambiarla sigue copiando igual, y conserva la que tenía.
    [Fact]
    public async Task A_disk_that_refuses_it_keeps_copying()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Se hace con permisos de Unix");
        using var src = new TempDir("src");
        using var usb = new TempDir("usb");
        Directory.CreateDirectory(Path.Combine(usb.Path, "x"));
        await using var engine = CopyEngine.Create();
        var target = await engine.AddTargetAsync(usb.Path);
        await CopyAsync(engine, target, src.File("x/a.bin", 5_000));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(usb.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            engine.Notes.Write(target, _note);
            var file = new FileInfo(src.File("b.bin", 5_000));
            await engine.CopyFiles([new PlacedFile(file.FullName, target, "x/b.bin", file.Length, file.LastWriteTimeUtc)]).Completion.WaitAsync(_timeout, Ct);
            Assert.True(File.Exists(Path.Combine(usb.Path, "x", "b.bin")));
            Assert.Equal("", (await engine.Notes.ReadAsync(usb.Path))?.Text);
            Assert.True(await target.IsConnectedAsync());
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(usb.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }
}
