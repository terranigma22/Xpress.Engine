using Xpress.Engine.Convert;
using Xpress.Engine.Server.Modules.Convert.Shared;
using Xpress.Engine.Server.Shared;

namespace Xpress.Engine.Server.Modules.Convert.Features.Jobs;

/// <summary>La cola, en su orden, y cómo va cada uno. Se pregunta cada segundo mientras se mira.</summary>
internal sealed class ListJobs : IEndpoint
{
    /// <param name="Profile">Con lo que se convierte.</param>
    /// <param name="ProfileName">Cómo lo llamó quien lo pidió.</param>
    /// <param name="Progress">De 0 a 1.</param>
    /// <param name="Speed">Cuántas veces más rápido que verlo.</param>
    /// <param name="Length">Lo que ocupa el original.</param>
    /// <param name="Seconds">Lo que dura.</param>
    /// <param name="OutputLength">Lo que ocupa el resultado, cuando está.</param>
    /// <param name="Acceleration">Con qué se comprime.</param>
    /// <param name="Problem">Por qué falló.</param>
    internal sealed record Item(
        Guid Id, string Source, string Output, OutputFormat Format, ConvertProfile Profile, string? ProfileName,
        JobState State, double Progress, double? Speed, double? SecondsLeft, long? Length, double? Seconds, SizeEstimate? Estimate, long? OutputLength,
        Acceleration? Acceleration, Problem? Problem, DateTimeOffset AddedAt, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, double? Took);

    public void Map(IEndpointRouteBuilder api) => api.MapGet("/jobs", HandleAsync)
        .WithName("listConversions").WithSummary("The queue, in order, and how each conversion is going.");

    private static Task<Result<List<Item>>> HandleAsync(ConvertEngine engine, ConvertErrors errors)
    {
        return Task.FromResult<Result<List<Item>>>(engine.Queue.Jobs.Select(job => new Item(
            job.Id, job.Request.Source, job.Request.Output, job.Request.Profile.Format, job.Request.Profile, job.Request.ProfileName,
            job.State, job.Progress, job.Speed, job.SecondsLeft, job.Length, job.Seconds, job.Estimate, job.OutputLength,
            job.Acceleration, errors.Tell(job.Problem, job.Detail), job.AddedAt, job.StartedAt, job.EndedAt, job.Took)).ToList());
    }
}
