using System.ComponentModel;
using Xpress.Engine.Convert.Media;
using Xpress.Engine.Convert.Planning;
using Xpress.Engine.Convert.Tools;

namespace Xpress.Engine.Convert.Jobs;

/// <summary>Cómo acabó un trabajo.</summary>
/// <param name="Problem">Null si está hecho.</param>
internal sealed record Outcome(ConvertProblem? Problem, string? Detail = null, long? OutputLength = null, Acceleration? Acceleration = null);

/// <summary>Lo que se va sabiendo mientras corre.</summary>
internal interface IJobListener
{
    public void Known(MediaFile media, SizeEstimate? estimate, Acceleration acceleration);

    public void Advanced(Advance advance);

    public void Checking();
}

/// <summary>
/// Hace un trabajo de principio a fin: lo mira, lo convierte en un fichero provisional, lo comprueba y solo entonces le pone su nombre. Pase lo que
/// pase contesta, y no deja nada a medias.
/// </summary>
internal sealed class JobRunner(ITools tools, MediaReader reader, Hardware hardware, OutputCheck check, string workFolder)
{
    public const string Unfinished = ".xpart";

    /// <summary>Con menos no se empieza, y si falla con menos, es que se llenó.</summary>
    private const long _leastRoom = 50L * 1024 * 1024;

    public async Task<Outcome> RunAsync(ConvertRequest request, IJobListener listener, Brake brake, CancellationToken cancel)
    {
        var partial = request.Output + Unfinished;
        try
        {
            var outcome = await ConvertAsync(request, partial, listener, brake, cancel).ConfigureAwait(false);
            if (outcome.Problem is not null)
            {
                Forget(partial);
            }

            return outcome;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Forget(partial);
            throw;
        }
        catch (Exception e)
        {
            // Lo inesperado falla solo este trabajo: la cola sigue.
            Forget(partial);
            return new Outcome(ProblemOf(e), e.Message);
        }
    }

    private async Task<Outcome> ConvertAsync(ConvertRequest request, string partial, IJobListener listener, Brake brake, CancellationToken cancel)
    {
        var analysis = await reader.ReadAsync(request.Source, cancel).ConfigureAwait(false);
        if (analysis.Media is not { } media)
        {
            return new Outcome(analysis.Problem, analysis.Detail);
        }

        var profile = request.Profile;
        if (Feasible.FindProblem(media, request, out var tracks) is { } impossible)
        {
            return new Outcome(impossible);
        }

        if (!request.Overwrite && File.Exists(request.Output))
        {
            return new Outcome(ConvertProblem.OutputExists);
        }

        var estimate = SizeGuess.Of(media, profile, tracks!);
        Directory.CreateDirectory(Path.GetDirectoryName(request.Output)!);
        var free = FreeIn(request.Output);
        if (free < _leastRoom || estimate is { IsExact: true } && free < estimate.Bytes)
        {
            return new Outcome(ConvertProblem.NoRoom);
        }

        var means = await ChooseAsync(media, profile).WaitAsync(cancel).ConfigureAwait(false);
        listener.Known(media, estimate, means.Encoder);

        using var folder = new WorkFolder(workFolder);
        var (files, failure) = await folder.PrepareAsync(media, tracks!, tools, brake, cancel).ConfigureAwait(false);
        if (failure is not null)
        {
            return Failed(failure, request);
        }

        var result = await RunAsync(means).ConfigureAwait(false);
        if (!result.IsGood && means != Means.Plain)
        {
            // La tarjeta no pudo con este: una vez más, sin ella.
            means = Means.Plain;
            listener.Known(media, estimate, means.Encoder);
            result = await RunAsync(means).ConfigureAwait(false);
        }

        if (!result.IsGood)
        {
            return Failed(result, request);
        }

        listener.Checking();
        if (await check.FindProblemAsync(partial, media, profile, tracks!, cancel).ConfigureAwait(false) is { } problem)
        {
            return new Outcome(problem, Detail(result), Acceleration: means.Encoder);
        }

        cancel.ThrowIfCancellationRequested();
        File.Move(partial, request.Output, request.Overwrite);
        return new Outcome(null, OutputLength: new FileInfo(request.Output).Length, Acceleration: means.Encoder);

        Task<ToolResult> RunAsync(Means with)
        {
            var progress = new ProgressReader(media.Seconds, listener.Advanced);
            var arguments = CommandBuilder.Convert(media, profile, tracks!, files, with, partial);
            return tools.RunAsync(new ToolCommand(Tool.Ffmpeg, arguments, folder.FullPath, progress.Read, brake), cancel);
        }
    }

    private async Task<Means> ChooseAsync(MediaFile media, ConvertProfile profile)
    {
        var codec = FormatRules.VideoOf(profile);
        if (FormatRules.Of(profile.Format).Video.Length == 0 || codec == VideoCodec.Copy)
        {
            return Means.Plain;
        }

        var wanted = (profile.Video ?? new()).Acceleration;
        return Means.Of(media.Video!, wanted, await hardware.ChooseAsync(wanted, codec).ConfigureAwait(false));
    }

    private static Outcome Failed(ToolResult result, ConvertRequest request) => new(
        result.IsStalled ? ConvertProblem.Stalled
        : !File.Exists(request.Source) ? ConvertProblem.SourceMissing
        : FreeIn(request.Output) < _leastRoom ? ConvertProblem.NoRoom
        : ConvertProblem.ToolFailed,
        Detail(result));

    private static string? Detail(ToolResult result) => result.Errors is "" ? null : result.Errors;

    private static ConvertProblem ProblemOf(Exception error) => error switch
    {
        FileNotFoundException => ConvertProblem.SourceMissing,
        UnauthorizedAccessException or IOException => ConvertProblem.OutputNotWritable,
        Win32Exception => ConvertProblem.ToolFailed,
        _ => ConvertProblem.Unexpected,
    };

    /// <returns>Null si no se sabe: entonces se intenta.</returns>
    private static long? FreeIn(string output)
    {
        try
        {
            return new DriveInfo(Path.GetDirectoryName(output)!).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }   // una carpeta de red, por ejemplo
    }

    public static void Forget(string partial)
    {
        try
        {
            File.Delete(partial);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // el disco ya no está; al volver a intentarlo se escribe encima
    }
}
