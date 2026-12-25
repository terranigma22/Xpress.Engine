using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Xpress.Engine.Index;
using Xpress.Engine.Server.Modules.Index.Shared;
using Xpress.Engine.Server.Shared;
using Xpress.Engine.Server.Shared.Errors;

namespace Xpress.Engine.Server.Modules.Index.Features.Places;

/// <summary>
/// La tabla de nombres de un disco NTFS, leída por un programa con permisos de administrador (<c>--ntfs-tables</c>): el servidor no los tiene. Pide
/// una cuando el sitio dice <c>needs: "table"</c>. Cómo va escrita, en docs/api.md.
/// </summary>
internal sealed class DeliverTable : IEndpoint
{
    public void Map(IEndpointRouteBuilder api) => api.MapPut("/places/{id}/table", HandleAsync)
        .WithName("deliverIndexTable").WithSummary("Delivers the whole NTFS name table of an indexed disk, so it is not walked.")
        .Accepts<Stream>("application/octet-stream")
        .Fails(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

    /// <param name="stamp">Hasta dónde está al día la tabla. Se devuelve tal cual en el sitio.</param>
    private static async Task<Result> HandleAsync(Guid id, string stamp, HttpContext context, DiskIndex index, IndexErrors errors, CancellationToken cancel)
    {
        // Millones de nombres, al paso que los dé un disco lento: ni tope de tamaño ni de velocidad.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = null;
        }

        if (context.Features.Get<IHttpMinRequestBodyDataRateFeature>() is { } rate)
        {
            rate.MinDataRate = null;
        }

        return errors.Of(await index.DeliverTableAsync(id, context.Request.Body, stamp, cancel));
    }
}
