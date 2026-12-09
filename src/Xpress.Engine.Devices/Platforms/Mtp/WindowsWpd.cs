using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace Xpress.Engine.Devices.Platforms.Mtp;

/// <summary>
/// WPD de Windows con interop propia: COM con los generadores de .NET (sin reflexión, sin
/// MediaDevices). Solo lo que hace falta para listar teléfonos y leer sus almacenamientos; el
/// dispositivo se abre en solo lectura y se cierra en cada lectura.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WindowsWpd : IWpd, IMtpConnector
{
    private static readonly StrategyBasedComWrappers Wrappers = new();

    public IReadOnlyList<string> Devices()
    {
        EnsureCom();
        var manager = Create<IPortableDeviceManager>(ClsidPortableDeviceManager, typeof(IPortableDeviceManager).GUID);
        try
        {
            manager.RefreshDeviceList();
            uint count = 0;
            manager.GetDevices(null, &count);
            if (count == 0) return [];
            var ids = new nint[count];
            fixed (nint* p = ids) manager.GetDevices(p, &count);
            return Strings(ids, (int)count);
        }
        finally { Release(manager); }
    }

    public WpdDevice Read(string pnpId)
    {
        EnsureCom();
        var client = Create<IPortableDeviceValues>(ClsidPortableDeviceValues, typeof(IPortableDeviceValues).GUID);
        var device = Create<IPortableDevice>(ClsidPortableDeviceFtm, typeof(IPortableDevice).GUID);
        try
        {
            client.SetStringValue(Keys.ClientName, "Xpress");
            client.SetUnsignedIntegerValue(Keys.ClientMajorVersion, 1);
            client.SetUnsignedIntegerValue(Keys.ClientMinorVersion, 0);
            client.SetUnsignedIntegerValue(Keys.ClientRevision, 0);
            client.SetUnsignedIntegerValue(Keys.ClientSecurityQos, SecurityImpersonation);
            // Solo lectura y compartido: mirar el teléfono no le quita el sitio al Explorador ni a nadie.
            client.SetUnsignedIntegerValue(Keys.ClientDesiredAccess, GenericRead);
            client.SetUnsignedIntegerValue(Keys.ClientShareMode, FileShareReadWrite);
            device.Open(pnpId, client);
            try
            {
                var content = device.Content();
                var properties = content.Properties();
                var info = properties.GetValues(DeviceObjectId, 0);
                var protocol = ReadString(info, Keys.DeviceProtocol);
                var storages = new List<WpdStorage>();
                // Una cámara (PTP) o un reproductor no son teléfonos para copiar: no se mira más.
                if (protocol?.StartsWith("MTP", StringComparison.OrdinalIgnoreCase) == true)
                    foreach (var id in Children(content, DeviceObjectId))
                    {
                        var values = properties.GetValues(id, 0);
                        if (ReadGuid(values, Keys.ObjectContentType) != ContentTypeFunctionalObject
                            || ReadGuid(values, Keys.FunctionalObjectCategory) != FunctionalCategoryStorage) continue;
                        storages.Add(new WpdStorage(id,
                            ReadString(values, Keys.ObjectPersistentUniqueId),
                            ReadString(values, Keys.StorageDescription) ?? ReadString(values, Keys.ObjectName),
                            ReadString(values, Keys.StorageSerialNumber),
                            (long)Math.Min(ReadUInt64(values, Keys.StorageCapacity), long.MaxValue),
                            (long)Math.Min(ReadUInt64(values, Keys.StorageFreeSpaceInBytes), long.MaxValue)));
                    }
                return new WpdDevice(protocol, ReadString(info, Keys.DeviceSerialNumber), ReadString(info, Keys.DeviceManufacturer),
                    ReadString(info, Keys.DeviceModel), ReadString(info, Keys.DeviceFriendlyName), storages);
            }
            finally { device.Close(); }
        }
        finally
        {
            Release(device);
            Release(client);
        }
    }

    internal static List<string> Children(IPortableDeviceContent content, string parent)
    {
        var result = new List<string>();
        var objects = content.EnumObjects(0, parent, null);
        try
        {
            var batch = stackalloc nint[16];
            while (true)
            {
                uint fetched = 0;
                var hr = objects.Next(16, batch, &fetched);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                for (var i = 0; i < fetched; i++)
                {
                    result.Add(Marshal.PtrToStringUni(batch[i]) ?? "");
                    Marshal.FreeCoTaskMem(batch[i]);
                }
                if (hr != 0 || fetched == 0) return result;   // S_FALSE: no quedan más
            }
        }
        finally { Release(objects); }
    }

    private static List<string> Strings(nint[] pointers, int count)
    {
        var result = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            result.Add(Marshal.PtrToStringUni(pointers[i]) ?? "");
            Marshal.FreeCoTaskMem(pointers[i]);
        }
        return result;
    }

    // Una propiedad que el teléfono no tiene devuelve error: es «no se sabe», no un fallo.
    internal static string? ReadString(IPortableDeviceValues values, in PropertyKey key)
    {
        nint text = 0;
        if (values.GetStringValue(key, &text) < 0 || text == 0) return null;
        try { return Marshal.PtrToStringUni(text); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    internal static ulong ReadUInt64(IPortableDeviceValues values, in PropertyKey key)
    {
        ulong value = 0;
        return values.GetUnsignedLargeIntegerValue(key, &value) < 0 ? 0 : value;
    }

    internal static Guid ReadGuid(IPortableDeviceValues values, in PropertyKey key)
    {
        Guid value = default;
        return values.GetGuidValue(key, &value) < 0 ? default : value;
    }

    internal static T Create<T>(Guid clsid, Guid iid) where T : class
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(clsid, 0, ClsctxInprocServer, iid, out var pointer));
        try { return (T)Wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance); }
        finally { Marshal.Release(pointer); }
    }

    /// <summary>Suelta el objeto COM ya, sin esperar al recolector (el teléfono queda libre antes).</summary>
    internal static void Release(object com)
    {
        if (com is ComObject o) o.FinalRelease();
    }

    // El hilo del pool entra en el apartamento multihilo; si ya estaba en uno, vale igual.
    internal static void EnsureCom() => _ = CoInitializeEx(0, CoinitMultithreaded);

    internal const string DeviceObjectId = "DEVICE";
    private const uint ClsctxInprocServer = 1;
    private const uint CoinitMultithreaded = 0;
    internal const uint GenericRead = 0x80000000;
    internal const uint FileShareReadWrite = 0x1 | 0x2;
    internal const uint SecurityImpersonation = 0x20000;

    private static readonly Guid ClsidPortableDeviceManager = new("0AF10CEC-2ECD-4B92-9581-34F6AE0637F3");
    internal static readonly Guid ClsidPortableDeviceFtm = new("F7C0039A-4762-488A-B4B3-760EF9A1BA9B");
    internal static readonly Guid ClsidPortableDeviceValues = new("0C15D503-D017-47CE-9016-7B3F978721CC");
    internal static readonly Guid ContentTypeFunctionalObject = new("99ED0160-17FF-4C44-9D98-1D7A6F941921");
    private static readonly Guid FunctionalCategoryStorage = new("23F05BBC-15DE-4C2A-A55B-A9AF5CE412EF");

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint coInit);
}

/// <summary>PROPERTYKEY de WPD.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct PropertyKey(Guid fmtId, uint pid)
{
    public readonly Guid FmtId = fmtId;
    public readonly uint Pid = pid;
}

/// <summary>Las propiedades de PortableDevice.h que se usan.</summary>
internal static class Keys
{
    private static readonly Guid Object = new("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C");
    private static readonly Guid Functional = new("8F052D93-ABCA-4FC5-A5AC-B01DF4DBE598");
    private static readonly Guid Storage = new("01A3057A-74D6-4E80-BEA7-DC4C212CE50A");
    private static readonly Guid Device = new("26D4979A-E643-4626-9E2B-736DC0C92FDC");
    private static readonly Guid Client = new("204D9F0C-2292-4080-9F42-40664E70F859");

    public static readonly PropertyKey ObjectParentId = new(Object, 3);
    public static readonly PropertyKey ObjectName = new(Object, 4);
    public static readonly PropertyKey ObjectPersistentUniqueId = new(Object, 5);
    public static readonly PropertyKey ObjectFormat = new(Object, 6);
    public static readonly PropertyKey ObjectContentType = new(Object, 7);
    public static readonly PropertyKey ObjectSize = new(Object, 11);
    public static readonly PropertyKey ObjectOriginalFileName = new(Object, 12);
    public static readonly PropertyKey ObjectDateModified = new(Object, 19);
    public static readonly PropertyKey ResourceDefault = new(new Guid("E81E79BE-34F0-41BF-B53F-F1A06AE87842"), 0);
    public static readonly PropertyKey FunctionalObjectCategory = new(Functional, 2);
    public static readonly PropertyKey StorageCapacity = new(Storage, 4);
    public static readonly PropertyKey StorageFreeSpaceInBytes = new(Storage, 5);
    public static readonly PropertyKey StorageDescription = new(Storage, 7);
    public static readonly PropertyKey StorageSerialNumber = new(Storage, 8);
    public static readonly PropertyKey DeviceProtocol = new(Device, 6);
    public static readonly PropertyKey DeviceManufacturer = new(Device, 7);
    public static readonly PropertyKey DeviceModel = new(Device, 8);
    public static readonly PropertyKey DeviceSerialNumber = new(Device, 9);
    public static readonly PropertyKey DeviceFriendlyName = new(Device, 12);
    public static readonly PropertyKey ClientName = new(Client, 2);
    public static readonly PropertyKey ClientMajorVersion = new(Client, 3);
    public static readonly PropertyKey ClientMinorVersion = new(Client, 4);
    public static readonly PropertyKey ClientRevision = new(Client, 5);
    public static readonly PropertyKey ClientSecurityQos = new(Client, 8);
    public static readonly PropertyKey ClientDesiredAccess = new(Client, 9);
    public static readonly PropertyKey ClientShareMode = new(Client, 10);
}

// Las interfaces COM, con sus métodos en el orden exacto de la tabla virtual. Los que no se usan
// quedan como huecos sin parámetros: ocupan su sitio y nunca se llaman.

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("A1567595-4C2F-4574-A6FA-ECEF917B9A40")]
internal unsafe partial interface IPortableDeviceManager
{
    void GetDevices(nint* ids, uint* count);
    void RefreshDeviceList();
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("625E2DF8-6392-4CF0-9AD1-3CFA5F17775C")]
internal partial interface IPortableDevice
{
    void Open(string pnpId, IPortableDeviceValues clientInfo);
    void SendCommand();
    IPortableDeviceContent Content();
    void Capabilities();
    void Cancel();
    void Close();
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("6A96ED84-7C73-4480-9938-BF5AF477D426")]
internal unsafe partial interface IPortableDeviceContent
{
    IEnumPortableDeviceObjectIDs EnumObjects(uint flags, string parentId, IPortableDeviceValues? filter);
    IPortableDeviceProperties Properties();
    IPortableDeviceResources Transfer();
    void CreateObjectWithPropertiesOnly(IPortableDeviceValues values, nint* objectId);
    void CreateObjectWithPropertiesAndData(IPortableDeviceValues values, out IStream data, uint* optimalWriteBufferSize, nint* cookie);
    void Delete(uint options, IPortableDevicePropVariantCollection objectIds, nint* results);
}

[GeneratedComInterface, Guid("10ECE955-CF41-4728-BFA0-41EEDF1BBF19")]
internal unsafe partial interface IEnumPortableDeviceObjectIDs
{
    [PreserveSig] int Next(uint count, nint* ids, uint* fetched);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("7F6D695C-03DF-4439-A809-59266BEEE3A6")]
internal unsafe partial interface IPortableDeviceProperties
{
    void GetSupportedProperties();
    void GetPropertyAttributes();
    /// <summary>Con <paramref name="keys"/> a 0, todas las propiedades del objeto.</summary>
    IPortableDeviceValues GetValues(string objectId, nint keys);
    /// <summary>S_FALSE si alguna propiedad no se pudo poner (el teléfono no la deja cambiar).</summary>
    [PreserveSig] int SetValues(string objectId, IPortableDeviceValues values, nint* results);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("6848F6F2-3155-4F86-B6F5-263EEEAB3143")]
internal unsafe partial interface IPortableDeviceValues
{
    void GetCount();
    void GetAt();
    void SetValue(in PropertyKey key, PropVariant* value);
    [PreserveSig] int GetValue(in PropertyKey key, PropVariant* value);
    void SetStringValue(in PropertyKey key, string value);
    [PreserveSig] int GetStringValue(in PropertyKey key, nint* value);
    void SetUnsignedIntegerValue(in PropertyKey key, uint value);
    void GetUnsignedIntegerValue();
    void SetSignedIntegerValue();
    void GetSignedIntegerValue();
    void SetUnsignedLargeIntegerValue(in PropertyKey key, ulong value);
    [PreserveSig] int GetUnsignedLargeIntegerValue(in PropertyKey key, ulong* value);
    void SetSignedLargeIntegerValue();
    void GetSignedLargeIntegerValue();
    void SetFloatValue();
    void GetFloatValue();
    void SetErrorValue();
    void GetErrorValue();
    void SetKeyValue();
    void GetKeyValue();
    void SetBoolValue();
    void GetBoolValue();
    void SetIUnknownValue();
    void GetIUnknownValue();
    void SetGuidValue(in PropertyKey key, in Guid value);
    [PreserveSig] int GetGuidValue(in PropertyKey key, Guid* value);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("FD8878AC-D841-4D17-891C-E6829CDB6934")]
internal unsafe partial interface IPortableDeviceResources
{
    void GetSupportedResources();
    void GetResourceAttributes();
    void GetStream(string objectId, in PropertyKey key, uint mode, uint* optimalBufferSize, out IStream stream);
}

[GeneratedComInterface, Guid("89B2E422-4F1B-4316-BCEF-A44AFEA83EB3")]
internal unsafe partial interface IPortableDevicePropVariantCollection
{
    void GetCount();
    void GetAt();
    void Add(PropVariant* value);
}

/// <summary>IStream de COM (con ISequentialStream delante, en la misma tabla). Solo hasta Revert.</summary>
[GeneratedComInterface, Guid("0000000C-0000-0000-C000-000000000046")]
internal unsafe partial interface IStream
{
    [PreserveSig] int Read(byte* buffer, uint count, uint* read);
    [PreserveSig] int Write(byte* buffer, uint count, uint* written);
    void Seek();
    void SetSize();
    void CopyTo();
    void Commit(uint flags);
    void Revert();
}

/// <summary>PROPVARIANT con lo que se usa: texto (VT_LPWSTR) y fecha (VT_DATE).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort Vt;
    public ushort Reserved1, Reserved2, Reserved3;
    public nint Value;
    public nint Value2;
}
