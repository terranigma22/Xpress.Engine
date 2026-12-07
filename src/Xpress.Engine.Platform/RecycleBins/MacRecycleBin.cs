using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Xpress.Engine.Copy;

namespace Xpress.Engine.Platform.RecycleBins;

/// <summary>Papelera del Finder: <c>-[NSFileManager trashItemAtURL:resultingItemURL:error:]</c>.</summary>
[SupportedOSPlatform("macos")]
internal sealed partial class MacRecycleBin : IRecycleBin
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    // Foundation se carga una vez: NSFileManager y NSURL viven ahí.
    private static readonly Lazy<bool> Foundation = new(() =>
        NativeLibrary.TryLoad("/System/Library/Frameworks/Foundation.framework/Foundation", out _));

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr objc_getClass(string name);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr sel_registerName(string name);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr Send(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr arg);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool SendBool(IntPtr receiver, IntPtr selector, IntPtr arg1, IntPtr arg2, out IntPtr error);

    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr SendString(IntPtr receiver, IntPtr selector, string arg);

    public void Recycle(string path)
    {
        if (!Foundation.Value) throw new PlatformNotSupportedException("Foundation");
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException(null, path);
        var pool = Send(Send(objc_getClass("NSAutoreleasePool"), sel_registerName("alloc")), sel_registerName("init"));
        try
        {
            var text = SendString(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), Path.GetFullPath(path));
            var url = Send(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
            var manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            if (!SendBool(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, out var error))
                throw new IOException(Describe(error) ?? path);
        }
        finally
        {
            Send(pool, sel_registerName("drain"));
        }
    }

    /// <summary>El texto de un NSError, o null.</summary>
    private static string? Describe(IntPtr error)
    {
        if (error == IntPtr.Zero) return null;
        var description = Send(error, sel_registerName("localizedDescription"));
        var utf8 = description == IntPtr.Zero ? IntPtr.Zero : Send(description, sel_registerName("UTF8String"));
        return utf8 == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(utf8);
    }
}
