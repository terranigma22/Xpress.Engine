using System.Diagnostics;

namespace Xpress.Engine.Server.Services;

/// <summary>Memoria real del proceso (lo que ve el sistema), no la contabilidad del presupuesto del engine.</summary>
public readonly record struct ProcessMemory(long WorkingSet, long PrivateBytes, long GcHeap, long Committed)
{
    public static ProcessMemory Read()
    {
        using var process = Process.GetCurrentProcess();
        return new(process.WorkingSet64, process.PrivateMemorySize64,
            GC.GetTotalMemory(forceFullCollection: false), GC.GetGCMemoryInfo().TotalCommittedBytes);
    }
}

/// <summary>Piezas de JSON comunes a <c>/api/health</c> y <c>/api/snapshot</c>.</summary>
public static class EngineStatus
{
    public static object ProcessJson(ProcessMemory memory) => new
    {
        workingSet = memory.WorkingSet,
        privateBytes = memory.PrivateBytes,
        gcHeap = memory.GcHeap,
        committed = memory.Committed,
    };

    /// <summary>Salud de los servicios de fondo, o null si el engine no la da.</summary>
    public static object? HealthJson(EngineHealthInfo? health) => health is null ? null : new
    {
        state = health.State.ToString(),
        health.Component,
        health.Reason,
        health.Faults,
    };

    public static string MemoryModeText(CopyEngine engine) => engine.MemoryMode == MemoryMode.Bounded ? "bounded" : "throughput";
}
