namespace Xpress.Engine.Host.Services;

// Ajustes del engine que la app deja cambiar (Configuración › General). Los valores por defecto son
// los del engine. Los de EngineOptions se fijan al crear el engine (valen al reiniciar); los de
// TargetConfig, al dar de alta cada dispositivo (valen al conectarlo).
public sealed partial class Settings
{
    /// <summary>Cómo copia un disco compartido los pequeños: «direct» (cada destino, como la suite) o «shared» (por el lector).</summary>
    public static readonly string[] SmallFileModes = ["direct", "shared"];

    /// <summary>Límites de «pequeño» que se ofrecen, en KB.</summary>
    public static readonly int[] SmallFileLimitsKb = [256, 512, 1024, 2048, 4096, 8192];

    /// <summary>Trozos compartidos que se ofrecen, en MB.</summary>
    public static readonly int[] SharedChunksMb = [1, 2, 4, 7, 8, 16];

    // EngineOptions (al reiniciar).
    public bool CopyEmptyFiles { get; set; }
    public int SharedChunkMb { get; set; } = 7;
    public bool WatchFolders { get; set; } = true;
    public bool RecordOutsideDeletes { get; set; } = true;
    public bool RecordOutsideCopies { get; set; } = true;

    // TargetConfig (al conectar cada dispositivo).
    public string SmallFiles { get; set; } = "direct";
    public int SmallFileLimitKb { get; set; } = 1024;
    public bool VerifySize { get; set; } = true;
    public bool AutoRequeueNoRoom { get; set; } = true;

    /// <summary>Lo de la copia que va en la configuración de cada destino.</summary>
    public TargetConfig ApplyCopy(TargetConfig config)
    {
        lock (_sync)
            return config with
            {
                SmallFiles = SmallFiles == "shared" ? SmallFileCopy.Shared : SmallFileCopy.Direct,
                SmallFileLimit = SmallFileLimitKb * 1024L,
                Verify = VerifySize ? VerifyMode.Size : VerifyMode.None,
                AutoRequeueNoRoom = AutoRequeueNoRoom,
            };
    }

    /// <summary>Lo de la copia que va en las opciones del engine.</summary>
    public EngineOptions ApplyCopy(EngineOptions options)
    {
        lock (_sync)
            return options with
            {
                CopyEmptyFiles = CopyEmptyFiles,
                SharedChunk = SharedChunkMb * 1024L * 1024,
                WatchFolders = WatchFolders,
                RecordOutsideDeletes = RecordOutsideDeletes,
                RecordOutsideCopies = RecordOutsideCopies,
            };
    }

    /// <summary>¿Hay algo guardado que el engine en marcha aún no usa? Se arregla al reiniciar.</summary>
    private bool CopyRestartRequired(CopyEngine? engine) => engine is not null && (
        engine.Options.CopyEmptyFiles != CopyEmptyFiles
        || engine.Options.SharedChunk != SharedChunkMb * 1024L * 1024
        || engine.Options.WatchFolders != WatchFolders
        || engine.Options.RecordOutsideDeletes != RecordOutsideDeletes
        || engine.Options.RecordOutsideCopies != RecordOutsideCopies);

    private string? ValidateCopy(SettingsRequest r)
    {
        if (r.SmallFiles is not null && !SmallFileModes.Contains(r.SmallFiles))
            return $"Copia de pequeños desconocida: {r.SmallFiles}";
        if (r.SmallFileLimitKb is { } kb && !SmallFileLimitsKb.Contains(kb))
            return $"Límite de pequeños no admitido: {kb} KB";
        if (r.SharedChunkMb is { } mb && !SharedChunksMb.Contains(mb))
            return $"Trozo compartido no admitido: {mb} MB";
        return null;
    }

    private void ApplyCopy(SettingsRequest r)
    {
        if (r.CopyEmptyFiles is { } empty) CopyEmptyFiles = empty;
        if (r.SharedChunkMb is { } chunk) SharedChunkMb = chunk;
        if (r.WatchFolders is { } watch) WatchFolders = watch;
        if (r.RecordOutsideDeletes is { } deletes) RecordOutsideDeletes = deletes;
        if (r.RecordOutsideCopies is { } copies) RecordOutsideCopies = copies;
        if (r.SmallFiles is not null) SmallFiles = r.SmallFiles;
        if (r.SmallFileLimitKb is { } limit) SmallFileLimitKb = limit;
        if (r.VerifySize is { } verify) VerifySize = verify;
        if (r.AutoRequeueNoRoom is { } requeue) AutoRequeueNoRoom = requeue;
    }
}
