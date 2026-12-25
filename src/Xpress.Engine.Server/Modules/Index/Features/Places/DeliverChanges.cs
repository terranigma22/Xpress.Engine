using Xpress.Engine.Index;
using Xpress.Engine.Server.Modules.Index.Shared;
using Xpress.Engine.Server.Shared;
using Xpress.Engine.Server.Shared.Errors;

namespace Xpress.Engine.Server.Modules.Index.Features.Places;

/// <summary>Lo que cambió en un disco NTFS desde <c>stamp</c>, sacado de su diario de cambios: se miran solo esas carpetas.</summary>
internal sealed class DeliverChanges : IEndpoint
{
    /// <param name="Folders">Desde la raíz del disco, sin repetir: <c>Series\Norte</c>. Vacía, la raíz.</param>
    /// <param name="Stamp">Hasta dónde llega esto.</param>
    internal sealed record Request(IReadOnlyList<string> Folders, string Stamp);

    public void Map(IEndpointRouteBuilder api) => api.MapPost("/places/{id}/changes", HandleAsync)
        .WithName("deliverIndexChanges").WithSummary("Delivers the folders of an indexed NTFS disk that changed since its stamp.")
        .Fails(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

    private static Task<Result> HandleAsync(Guid id, Request request, DiskIndex index, IndexErrors errors)
    {
        return Task.FromResult(errors.Of(index.DeliverChanges(id, request.Folders, request.Stamp)));
    }
}
