using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Xpress.Engine.Copy;

namespace Xpress.Engine.Platform.RecycleBins;

/// <summary>Papelera del Explorador de Windows (SHFileOperation con «deshacer»), sin diálogos.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsRecycleBin : IRecycleBin
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOpStruct op);

    public void Recycle(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException(null, path);
        var op = new ShFileOpStruct
        {
            Func = FoDelete,
            From = Path.GetFullPath(path) + "\0\0",   // lista terminada en doble nulo
            // Sin «deshacer» posible (unidad sin papelera), avisa en vez de borrar del todo: con
            // FOF_NOERRORUI, eso es un error y el origen se queda.
            Flags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning),
        };
        var result = SHFileOperation(ref op);
        if (result != 0 || op.AnyOperationsAborted != 0)
            throw new IOException($"SHFileOperation 0x{result:X}");
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException(path);
    }
}
