using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Textos del engine en recursos: inglés por defecto (sea cual sea el idioma del sistema), español
/// con <see cref="EngineOptions.Culture"/>, y un <see cref="ReasonCode"/> estable en los eventos.
/// </summary>
public sealed partial class LocalizationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es");

    [Fact]
    public void Culture_defaults_to_null_and_means_english()
    {
        Assert.Null(new EngineOptions().Culture);
        Assert.Equal("Empty file (0 bytes): not copied.", Texts.For(null).Reason(ReasonCode.EmptyFile).Text);
    }

    [Fact]
    public async Task Default_is_english_even_if_the_system_is_in_spanish()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = Spanish;
            using var dst = new TempDir("dst");
            await using var engine = CopyEngine.Create();
            var e = Assert.Throws<ArgumentException>(() => engine.AddTarget(dst.Path, new TargetConfig { Read = Read.Isolated(chunk: 0) }));
            Assert.Equal("Read.Isolated: the chunk is out of range.", e.Message);
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Theory]
    [InlineData(null, "Empty file (0 bytes): not copied.")]
    [InlineData("es", "Fichero vacío (0 bytes): no se copia.")]
    [InlineData("es-MX", "Fichero vacío (0 bytes): no se copia.")]   // una variante usa su idioma
    [InlineData("fr", "Empty file (0 bytes): not copied.")]          // sin traducción: inglés
    public async Task Event_reasons_follow_the_culture_and_keep_their_code(string? culture, string expected)
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/vacio.txt", 0, seed: 2);

        await using var engine = CopyEngine.Create(new EngineOptions { Culture = culture is null ? null : CultureInfo.GetCultureInfo(culture) });
        await using var log = await EventLog.StartAsync(engine);
        await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);
        await log.WaitForAsync(e => e is FileSkipped, Timeout);

        var skipped = Assert.Single(log.Of<FileSkipped>());
        Assert.Equal(ReasonCode.EmptyFile, skipped.Code);
        Assert.Equal(expected, skipped.Reason);
    }

    [Fact]
    public async Task Validation_errors_follow_the_engine_culture()
    {
        using var dst = new TempDir("dst");
        await using var english = CopyEngine.Create();
        await using var spanish = CopyEngine.Create(new EngineOptions { Culture = Spanish });
        var bad = new TargetConfig { Read = Read.Isolated(chunk: 0) };

        Assert.Equal("Read.Isolated: the chunk is out of range.", Assert.Throws<ArgumentException>(() => english.AddTarget(dst.Path, bad)).Message);
        Assert.Equal("Read.Isolated: el trozo está fuera de rango.", Assert.Throws<ArgumentException>(() => spanish.AddTarget(dst.Path, bad)).Message);

        var missing = Path.Combine(dst.Path, "no-existe");
        Assert.Equal($"Target '{missing}' does not exist.", Assert.Throws<DirectoryNotFoundException>(() => english.AddTarget(missing)).Message);
        Assert.Equal($"No existe el destino '{missing}'.", Assert.Throws<DirectoryNotFoundException>(() => spanish.AddTarget(missing)).Message);
    }

    [Fact]
    public void Options_without_an_engine_follow_the_ui_culture()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            Assert.Equal("The custom folder needs a name.", Assert.Throws<ArgumentException>(() => new Structure(StructureMode.CustomFolder)).Message.Split(" (")[0]);
            Assert.Equal("Basic", MemoryPresets.Label(MemoryPreset.Basic));

            CultureInfo.CurrentUICulture = Spanish;
            Assert.Equal("La carpeta personalizada necesita un nombre.", Assert.Throws<ArgumentException>(() => new Structure(StructureMode.CustomFolder)).Message.Split(" (")[0]);
            Assert.Equal("Básico", MemoryPresets.Label(MemoryPreset.Basic));
            Assert.Equal("Advanced", MemoryPresets.Label(MemoryPreset.Advanced, CultureInfo.InvariantCulture));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void Both_languages_have_the_same_keys_and_placeholders()
    {
        var english = Entries(CultureInfo.InvariantCulture);
        var spanish = Entries(Spanish);
        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), spanish.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, text) in english)
            Assert.True(Placeholders(text).SetEquals(Placeholders(spanish[key])), $"Marcadores distintos en {key}");
    }

    [Fact]
    public void Every_reason_code_has_a_text()
    {
        var english = Entries(CultureInfo.InvariantCulture);
        foreach (var code in Enum.GetValues<ReasonCode>())
            Assert.True(english.ContainsKey(Texts.KeyOf(code)), $"Falta el texto de {code}");
    }

    [Fact]
    public void Every_key_used_by_the_engine_exists()
    {
        var english = Entries(CultureInfo.InvariantCulture);
        var source = Path.Combine(RepoRoot(), "src", "Xpress.Engine.Copy");
        var used = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => KeyUse().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(used);
        Assert.All(used, key => Assert.True(english.ContainsKey(key), $"La clave {key} no está en Strings.resx"));
    }

    private static Dictionary<string, string> Entries(CultureInfo culture)
    {
        var manager = new ResourceManager("Xpress.Engine.Copy.Resources.Strings", typeof(CopyEngine).Assembly);
        var set = manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No hay recursos para {culture.Name}.");
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!, StringComparer.Ordinal);
    }

    private static HashSet<string> Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Value)];

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Xpress.Engine.slnx"))) return dir.FullName;
        throw new InvalidOperationException("No se encuentra la raíz del repositorio.");
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    // texts.Get("Clave"), Texts.Format("Clave", …), Texts.Current.Get("Clave")…
    [GeneratedRegex(@"[Tt]exts(?:\.Current)?\.(?:Get|Format)\(""(\w+)""")]
    private static partial Regex KeyUse();
}
