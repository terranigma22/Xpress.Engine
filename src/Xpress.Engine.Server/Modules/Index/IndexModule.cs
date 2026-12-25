using Xpress.Engine.Index;
using Xpress.Engine.Server.Modules.Index.Shared;
using Xpress.Engine.Server.Shared;

namespace Xpress.Engine.Server.Modules.Index;

/// <summary>Buscar por nombre en discos enteros, estén conectados o no. Sus rutas se encuentran solas.</summary>
internal static class IndexModule
{
    /// <param name="folder">Dónde guarda lo suyo.</param>
    /// <param name="hasTables">Alguien entrega las tablas de los discos NTFS.</param>
    public static IServiceCollection AddIndexModule(this IServiceCollection services, string folder, bool hasTables) => services
        .AddSingleton(s => new DiskIndex(new IndexOptions   // el servidor lo cierra al parar
        {
            Folder = folder,
            WaitQuiet = s.GetRequiredService<IDiskTraffic>().WaitQuietAsync,
            HasTable = path => hasTables && NtfsDisk.Is(path),
        }))
        .AddSingleton<IndexErrors>();
}
