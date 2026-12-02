using System.Runtime.InteropServices;

namespace Xpress.Copy;

/// <summary>Devuelve la RAM libre del sistema, o <c>null</c> si no se sabe.</summary>
public interface IMemoryProbe
{
    long? AvailableBytes();
}

/// <summary>Sondas de memoria por sistema operativo.</summary>
public static partial class MemoryProbe
{
    /// <summary>La sonda adecuada para el sistema actual (Windows y Linux; en macOS no hay reserva).</summary>
    public static IMemoryProbe? Default { get; } =
        OperatingSystem.IsWindows() ? new WindowsProbe() :
        OperatingSystem.IsLinux() ? new LinuxProbe() :
        null;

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
