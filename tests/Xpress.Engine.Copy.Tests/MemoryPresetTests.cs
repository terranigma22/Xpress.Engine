namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Los tres niveles de memoria se definen en el engine y se resuelven para la RAM del equipo.
/// Básico e Intermedio mandan sobre los valores sueltos; Avanzado no impone nada.
/// </summary>
public sealed class MemoryPresetTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private const long Mb = 1024L * 1024;

    [Fact]
    public void Basic_is_bounded_with_two_gb_and_a_hard_per_device_limit()
    {
        var profile = MemoryPresets.For(MemoryPreset.Basic, 24 * Gb)!;

        Assert.Equal(MemoryPreset.Basic, profile.Preset);
        Assert.Equal(MemoryMode.Bounded, profile.Mode);
        Assert.Equal(2 * Gb, profile.SharedRam);
        Assert.Equal(512 * Mb, profile.ProcessRam);
        Assert.Equal(0, profile.ExtraRam);
        Assert.Equal(1 * Gb, profile.KeepFreeRam);
        Assert.True(profile.LimitRam);
    }

    [Fact]
    public void Balanced_uses_throughput_four_gb_and_an_extra_512_mb_per_device()
    {
        var profile = MemoryPresets.For(MemoryPreset.Balanced, 24 * Gb)!;

        Assert.Equal(MemoryPreset.Balanced, profile.Preset);
        Assert.Equal(MemoryMode.Throughput, profile.Mode);
        Assert.Equal(4 * Gb, profile.SharedRam);
        Assert.Equal(512 * Mb, profile.ProcessRam);
        Assert.Equal(512 * Mb, profile.ExtraRam);
        Assert.Equal(1 * Gb, profile.KeepFreeRam);
        Assert.False(profile.LimitRam);
    }

    [Fact]
    public void The_ceiling_is_trimmed_to_the_machine_ram_minus_the_reserve()
    {
        // 4 GB de PC → Básico cabe en 2 GB; 3 GB → solo 2 GB; 2 GB → 1 GB.
        Assert.Equal(2 * Gb, MemoryPresets.For(MemoryPreset.Basic, 4 * Gb)!.SharedRam);
        Assert.Equal(2 * Gb, MemoryPresets.For(MemoryPreset.Basic, 3 * Gb)!.SharedRam);
        Assert.Equal(1 * Gb, MemoryPresets.For(MemoryPreset.Basic, 2 * Gb)!.SharedRam);
        // Intermedio en un PC de 4 GB no pide 4: deja la reserva.
        Assert.Equal(3 * Gb, MemoryPresets.For(MemoryPreset.Balanced, 4 * Gb)!.SharedRam);
        // En un equipo mínimo nunca baja del trozo compartido.
        Assert.Equal(MemoryPresets.DefaultSharedChunk, MemoryPresets.For(MemoryPreset.Basic, 1 * Gb)!.SharedRam);
    }

    [Fact]
    public void Advanced_forces_nothing()
    {
        Assert.Null(MemoryPresets.For(MemoryPreset.Advanced, 24 * Gb));
    }

    [Theory]
    [InlineData(4, MemoryPreset.Basic)]
    [InlineData(8, MemoryPreset.Balanced)]
    [InlineData(16, MemoryPreset.Advanced)]
    public void The_recommendation_follows_the_machine_ram(int ramGb, MemoryPreset expected)
    {
        Assert.Equal(expected, MemoryPresets.Recommend(ramGb * Gb));
    }

    [Fact]
    public async Task Creating_the_engine_with_a_preset_applies_its_resolved_values()
    {
        var expected = MemoryPresets.For(MemoryPreset.Basic, Internal.MemoryManager.MachineRam())!;
        await using var engine = CopyEngine.Create(new EngineOptions { Preset = MemoryPreset.Basic });

        Assert.Equal(MemoryPreset.Basic, engine.Preset);
        Assert.Equal(expected, engine.Profile);
        Assert.Equal(expected.SharedRam, engine.SharedRam);
        Assert.Equal(MemoryMode.Bounded, engine.MemoryMode);
        Assert.Equal(512 * Mb, engine.ProcessRam);
        Assert.Equal(0, engine.ExtraRam);
        Assert.Equal(1 * Gb, engine.KeepFreeRam);
        Assert.True(engine.LimitRam);
    }

    [Fact]
    public async Task Changing_preset_updates_hot_values_and_reports_the_ceiling_for_a_restart()
    {
        await using var engine = CopyEngine.Create(new EngineOptions { Preset = MemoryPreset.Basic });
        var balanced = MemoryPresets.For(MemoryPreset.Balanced, Internal.MemoryManager.MachineRam())!;

        var restart = engine.ApplyMemory(balanced);

        Assert.True(restart);
        Assert.Equal(MemoryPreset.Balanced, engine.Preset);
        Assert.Equal(MemoryMode.Throughput, engine.MemoryMode);
        Assert.Equal(512 * Mb, engine.ExtraRam);
        Assert.False(engine.LimitRam);
        // El techo no cambia de tamaño en caliente: sigue siendo el del engine creado.
        Assert.Equal(MemoryPresets.For(MemoryPreset.Basic, Internal.MemoryManager.MachineRam())!.SharedRam, engine.SharedRam);
    }

    [Fact]
    public async Task A_preset_cannot_be_left_half_applied_by_the_caller()
    {
        await using var engine = CopyEngine.Create(new EngineOptions { Preset = MemoryPreset.Basic });
        var wrong = new MemoryProfile(MemoryPreset.Balanced, MemoryMode.Bounded, 1 * Gb, 256 * Mb, 0, 0, true);

        engine.ApplyMemory(wrong);

        // El engine vuelve a resolver Intermedio: no acepta los valores sueltos del cliente.
        Assert.Equal(MemoryPreset.Balanced, engine.Preset);
        Assert.Equal(MemoryMode.Throughput, engine.MemoryMode);
        Assert.Equal(512 * Mb, engine.ProcessRam);
        Assert.Equal(512 * Mb, engine.ExtraRam);
        Assert.Equal(1 * Gb, engine.KeepFreeRam);
        Assert.False(engine.LimitRam);
    }

    [Fact]
    public void Names_round_trip_and_unknown_names_fall_back_to_basic()
    {
        foreach (var preset in MemoryPresets.All)
            Assert.Equal(preset, MemoryPresets.Parse(MemoryPresets.Name(preset)));

        Assert.Equal(MemoryPreset.Basic, MemoryPresets.Parse("nope"));
        Assert.Equal(MemoryPreset.Basic, MemoryPresets.Parse(null));
        Assert.False(MemoryPresets.TryParse("nope", out _));
    }
}
