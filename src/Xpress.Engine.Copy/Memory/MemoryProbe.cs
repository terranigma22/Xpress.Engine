using System.Runtime.InteropServices;

namespace Xpress.Engine.Copy;

/// <summary>Devuelve la RAM libre del sistema, o <c>null</c> si no se sabe.</summary>
public interface IMemoryProbe
{
    long? AvailableBytes();
}

/// <summary>Sondas de memoria por sistema operativo.</summary>
public static partial class MemoryProbe
{
    /// <summary>La sonda adecuada para el sistema actual (Windows, Linux y macOS).</summary>
    public static IMemoryProbe? Default { get; } =
        OperatingSystem.IsWindows() ? new WindowsProbe() :
        OperatingSystem.IsLinux() ? new LinuxProbe() :
        OperatingSystem.IsMacOS() ? new MacProbe() :
        null;

    /// <summary>
    /// macOS: la misma cuenta que el Monitor de Actividad. Disponible = total − (fija + comprimida + de apps − purgable).
    /// La caché de ficheros cuenta como disponible: el sistema la suelta cuando hace falta.
    /// </summary>
    private sealed partial class MacProbe : IMemoryProbe
    {
        private const int HostVmInfo64 = 4;
        private const int HostVmInfo64Count = 38; // sizeof(vm_statistics64) / sizeof(int)

        [LibraryImport("libSystem.dylib")]
        private static partial uint mach_host_self();

        [LibraryImport("libSystem.dylib")]
        private static unsafe partial int host_statistics64(uint host, int flavor, int* info, ref uint count);

        public unsafe long? AvailableBytes()
        {
            try
            {
                var info = stackalloc int[HostVmInfo64Count];
                var count = (uint)HostVmInfo64Count;
                if (host_statistics64(mach_host_self(), HostVmInfo64, info, ref count) != 0) return null;
                // Índices de vm_statistics64 (natural_t = 4 bytes, contadores de 8 bytes):
                // wire 3, purgeable 22, compressor 32, internal 35.
                long wire = (uint)info[3], purgeable = (uint)info[22], compressor = (uint)info[32], internalPages = (uint)info[35];
                var used = (wire + compressor + internalPages - purgeable) * Environment.SystemPageSize;
                var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
                return Math.Clamp(total - used, 0, total);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }
    }

    private sealed class LinuxProbe : IMemoryProbe
    {
        public long? AvailableBytes()
        {
            try
            {
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal)) continue;
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    return long.Parse(parts[1]) * 1024;
                }
            }
            catch (IOException) { }
            return null;
        }
    }

    private sealed partial class WindowsProbe : IMemoryProbe
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

        public long? AvailableBytes()
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref status) ? (long)status.AvailPhys : null;
        }
    }
}
