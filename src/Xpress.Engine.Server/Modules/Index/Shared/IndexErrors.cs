using Xpress.Engine.Index;
using Xpress.Engine.Server.Shared;
using Xpress.Engine.Server.Shared.Errors;

namespace Xpress.Engine.Server.Modules.Index.Shared;

/// <summary>Los errores previstos del índice.</summary>
internal sealed class IndexErrors(ServerTexts texts)
{
    public Error PlaceNotFolder => texts.Error(StatusCodes.Status400BadRequest, nameof(PlaceNotFolder));

    public Error PlaceNotFound => texts.NotFound(nameof(PlaceNotFound));

    /// <param name="other">El que ya estaba.</param>
    public Error PlaceOverlaps(string other) => new(StatusCodes.Status409Conflict, nameof(PlaceOverlaps), texts.Text(nameof(PlaceOverlaps), other));

    public Error TableNotExpected => texts.Error(StatusCodes.Status409Conflict, nameof(TableNotExpected));

    public Error TableBroken => texts.Error(StatusCodes.Status400BadRequest, nameof(TableBroken));

    /// <summary>Lo que se contesta a una entrega.</summary>
    public Result Of(DeliveryOutcome outcome) => outcome switch
    {
        DeliveryOutcome.Taken => Result.Done,
        DeliveryOutcome.NotFound => PlaceNotFound,
        DeliveryOutcome.Broken => TableBroken,
        _ => TableNotExpected,
    };

    public Error SearchEmpty => texts.Error(StatusCodes.Status400BadRequest, nameof(SearchEmpty));
}
