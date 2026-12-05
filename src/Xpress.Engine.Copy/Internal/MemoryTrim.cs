using System.Runtime.InteropServices;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Devuelve al sistema el working set del proceso en Windows (equivale al <c>FullFlushMemory</c>
/// del Copier). En macOS y Linux no hace nada: el GC y la compactación del LOH ya devuelven la
/// memoria. No es una dependencia del núcleo: es una mejora opcional del host.
/// </summary>
internal static class MemoryTrim
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    public static void TrimWorkingSet()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var process = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(process.Handle, -1, -1);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Que no se pueda volcar el working set no puede tumbar la copia.
        }
    }
}
