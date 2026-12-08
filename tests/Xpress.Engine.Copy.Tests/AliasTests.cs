namespace Xpress.Engine.Copy.Tests;

/// <summary>El alias opcional de un destino: va en la foto y en el diario; vacío es sin alias; siempre en mayúsculas.</summary>
public sealed class AliasTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_target_has_no_alias_by_default_and_shows_the_one_it_is_given()
    {
        using var dst = new TempDir("dst");
        await using var engine = CopyEngine.Create();
        var target = engine.AddTarget(dst.Path);
        Assert.Null(target.Alias);
        Assert.Null(engine.GetSnapshot().Targets.Single().Alias);

        target.Alias = "  Ana ñandú ";
        Assert.Equal("ANA ÑANDÚ", target.Alias);
        Assert.Equal("ANA ÑANDÚ", engine.GetSnapshot().Targets.Single().Alias);

        target.Alias = "   ";
        Assert.Null(target.Alias);
    }

    [Fact]
    public async Task The_alias_survives_the_journal()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/a.bin", 50_000, seed: 1);
        JournalSession saved;
        await using (var engine = CopyEngine.Create())
        {
            var target = engine.AddTarget(dst.Path);
            target.Alias = "pepe";
            target.Pause();
            engine.Copy([Path.Combine(src.Path, "Show")], [target]);
            var deadline = DateTime.UtcNow + Timeout;
            while (target.WorkCount == 0 && DateTime.UtcNow < deadline) await Task.Delay(10, Ct);
            saved = engine.GetJournal()!;
        }
        Assert.Equal("PEPE", saved.Targets.Single().Alias);

        await using var again = CopyEngine.Create();
        again.Restore(saved);
        Assert.Equal("PEPE", again.Targets.Single().Alias);
    }
}
