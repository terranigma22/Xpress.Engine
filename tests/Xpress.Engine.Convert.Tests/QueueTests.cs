using Xpress.Engine.Convert.Jobs;
using Xpress.Engine.Convert.Tools;
using Xpress.Engine.Copy.Tests;

namespace Xpress.Engine.Convert.Tests;

/// <summary>La cola, con un FFmpeg de mentira: el orden, cuántos a la vez, parar, cancelar y lo que no se da por bueno.</summary>
public sealed class QueueTests : IAsyncDisposable
{
    private readonly TempDir _dir = new("convert");
    private readonly FakeTools _tools = new();
    private ConvertEngine? _engine;

    private JobQueue Queue => (_engine ??= Open()).Queue;

    private ConvertEngine Open() => new(new ConvertOptions { Folder = Path.Combine(_dir.Path, "data") }, _tools);

    private ConvertRequest Request(string name, bool overwrite = false) =>
        new(_dir.File($"in/{name}.mkv", 1000), OutputOf(name), new ConvertProfile(), Overwrite: overwrite);

    private string OutputOf(string name) => Path.Combine(_dir.Path, "out", name + ".mp4");

    private async Task<ConvertJob> WaitAsync(Guid? id, params JobState[] states)
    {
        for (var tries = 0; tries < 1000; tries++, await Task.Delay(10, TestContext.Current.CancellationToken))
        {
            if (Queue.Jobs.FirstOrDefault(job => job.Id == id) is { } job && states.Contains(job.State))
            {
                return job;
            }
        }

        throw new TimeoutException();
    }

    private static async Task<ToolResult> ForeverAsync(ToolCommand command, CancellationToken cancel)
    {
        FakeTools.Written(command);
        await Task.Delay(Timeout.Infinite, cancel);
        return FakeTools.Good;
    }

    [Fact]
    public async Task What_is_asked_is_converted_checked_and_named()
    {
        var job = await WaitAsync(Queue.Add([Request("a")])[0].Id, JobState.Done);
        Assert.Equal((1d, 500L, 1000L), (job.Progress, job.OutputLength, job.Length));
        Assert.True(File.Exists(OutputOf("a")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "out"), "*" + JobRunner.Unfinished));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir.Path, "data", "work")));
    }

    [Fact]
    public async Task Only_so_many_go_at_once_and_the_rest_wait_their_turn()
    {
        _tools.Convert = async (command, cancel) => { await Task.Delay(30, cancel); return FakeTools.Written(command); };
        var added = Queue.Add(Enumerable.Range(0, 7).Select(n => Request($"f{n}")));
        foreach (var one in added)
        {
            await WaitAsync(one.Id, JobState.Done);
        }

        Assert.Equal(2, _tools.MostAtOnce);
        Assert.Equal(7, _tools.Conversions.Count);
    }

    /// <summary>El fallo de siempre: al 95 % se daba por bueno y el cliente se llevaba un capítulo sin final.</summary>
    [Fact]
    public async Task A_failure_is_a_failure_however_far_it_got()
    {
        _tools.Convert = (command, _) =>
        {
            FakeTools.Written(command);
            command.OnLine!("out_time_us=97000000");
            command.OnLine!("progress=continue");
            return Task.FromResult(FakeTools.Bad("broken frame"));
        };
        var job = await WaitAsync(Queue.Add([Request("a")])[0].Id, JobState.Failed, JobState.Done);
        Assert.Equal((JobState.Failed, ConvertProblem.ToolFailed, "broken frame", 0.97), (job.State, job.Problem, job.Detail, job.Progress));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "out")));
    }

    [Fact]
    public async Task What_ends_well_but_is_cut_short_is_discarded()
    {
        _tools.SecondsOf = name => name.Contains(".mp4") ? 60 : 100;
        var job = await WaitAsync(Queue.Add([Request("a")])[0].Id, JobState.Failed, JobState.Done);
        Assert.Equal(ConvertProblem.Incomplete, job.Problem);
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "out")));
    }

    [Fact]
    public async Task Cancelling_is_real_when_it_comes_back()
    {
        _tools.Convert = ForeverAsync;
        var ids = Queue.Add([Request("a"), Request("b"), Request("c")]).Select(one => one.Id!.Value).ToHashSet();
        await WaitAsync(ids.First(), JobState.Converting);
        await Queue.CancelAsync(ids);
        Assert.All(Queue.Jobs, job => Assert.Equal(JobState.Cancelled, job.State));
        Assert.False(Directory.Exists(Path.Combine(_dir.Path, "out")) && Directory.GetFiles(Path.Combine(_dir.Path, "out")).Length > 0);
    }

    [Fact]
    public async Task A_paused_one_leaves_its_place_and_goes_on_later()
    {
        var go = new TaskCompletionSource();
        Queue.Change(new ConvertSettings(Parallel: 1));
        _tools.Convert = async (command, cancel) => { if (command.Arguments[^1].Contains("a.mp4")) { await go.Task.WaitAsync(cancel); } return FakeTools.Written(command); };
        var added = Queue.Add([Request("a"), Request("b")]);
        HashSet<Guid> first = [added[0].Id!.Value];
        await WaitAsync(added[0].Id, JobState.Converting);
        Queue.Pause(first);
        await WaitAsync(added[1].Id, JobState.Done);
        Assert.Equal(JobState.Paused, Queue.Jobs[0].State);
        Queue.Resume(first);
        go.SetResult();
        await WaitAsync(added[0].Id, JobState.Done);
    }

    [Fact]
    public async Task What_it_took_does_not_count_the_pause()
    {
        var go = new TaskCompletionSource();
        _tools.Convert = async (command, cancel) => { await go.Task.WaitAsync(cancel); return FakeTools.Written(command); };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var id = Queue.Add([Request("a")])[0].Id!.Value;
        await WaitAsync(id, JobState.Converting);
        Queue.Pause(new HashSet<Guid> { id });
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Queue.Resume(new HashSet<Guid> { id });
        go.SetResult();
        var job = await WaitAsync(id, JobState.Done);
        Assert.InRange(job.Took!.Value, 0, clock.Elapsed.TotalSeconds - 1.4);
    }

    [Fact]
    public async Task A_resumed_one_waits_for_the_one_that_took_its_place()
    {
        var (goA, goB) = (new TaskCompletionSource(), new TaskCompletionSource());
        var starts = 0;
        Queue.Change(new ConvertSettings(Parallel: 1));
        _tools.Convert = async (command, cancel) =>
        {
            Interlocked.Increment(ref starts);
            await (command.Arguments[^1].Contains("a.mp4") ? goA : goB).Task.WaitAsync(cancel);
            return FakeTools.Written(command);
        };
        var added = Queue.Add([Request("a"), Request("b")]);
        HashSet<Guid> first = [added[0].Id!.Value];
        await WaitAsync(added[0].Id, JobState.Converting);
        await UntilAsync(() => starts == 1);
        Queue.Pause(first);
        await WaitAsync(added[1].Id, JobState.Converting);
        await UntilAsync(() => starts == 2);

        Queue.Resume(first);
        Assert.Equal([JobState.Waiting, JobState.Converting], Queue.Jobs.Select(job => job.State));

        // Al llegarle el turno sigue el mismo: no empieza otra vez.
        goB.SetResult();
        await WaitAsync(added[1].Id, JobState.Done);
        Assert.Equal(JobState.Converting, Queue.Jobs[0].State);
        goA.SetResult();
        await WaitAsync(added[0].Id, JobState.Done);
        Assert.Equal(2, starts);
    }

    private static async Task UntilAsync(Func<bool> isTrue)
    {
        while (!isTrue())
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task With_everything_paused_nothing_starts()
    {
        Queue.Change(new ConvertSettings(IsPaused: true));
        var added = Queue.Add([Request("a")]);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Waiting, Queue.Jobs[0].State);
        Queue.Change(new ConvertSettings());
        await WaitAsync(added[0].Id, JobState.Done);
    }

    [Fact]
    public async Task Nothing_is_written_over_without_being_told_to()
    {
        _dir.File("out/a.mp4", 7);
        var refused = await WaitAsync(Queue.Add([Request("a")])[0].Id, JobState.Failed, JobState.Done);
        Assert.Equal(ConvertProblem.OutputExists, refused.Problem);
        Assert.Equal(7, new FileInfo(OutputOf("a")).Length);
        await WaitAsync(Queue.Add([Request("a", overwrite: true)])[0].Id, JobState.Done);
        Assert.Equal(500, new FileInfo(OutputOf("a")).Length);
    }

    [Fact]
    public void Two_jobs_never_write_the_same_file_nor_over_the_original()
    {
        _tools.Convert = ForeverAsync;
        var request = Request("a");
        Assert.NotNull(Queue.Add([request])[0].Id);
        Assert.Equal(ConvertProblem.OutputTaken, Queue.Add([request with { Output = request.Output.ToUpperInvariant() }])[0].Problem);
        Assert.Equal(ConvertProblem.OutputIsSource, Queue.Add([request with { Output = request.Source }])[0].Problem);
    }

    [Fact]
    public async Task What_a_close_cut_starts_again_by_itself()
    {
        _tools.Convert = ForeverAsync;
        Queue.Change(new ConvertSettings(Parallel: 1));
        var added = Queue.Add([Request("a"), Request("b")]);
        await WaitAsync(added[0].Id, JobState.Converting);
        await _engine!.DisposeAsync();
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, "out")));

        (_tools.Convert, _engine) = ((command, _) => Task.FromResult(FakeTools.Written(command)), null);
        foreach (var one in added)
        {
            await WaitAsync(one.Id, JobState.Done);
        }

        Assert.Equal(1, Queue.Settings.Parallel);
    }

    [Fact]
    public async Task A_failed_one_can_be_tried_again_moved_and_forgotten()
    {
        _tools.Convert = (_, _) => Task.FromResult(FakeTools.Bad("no"));
        var ids = Queue.Add([Request("a"), Request("b"), Request("c")]).Select(one => one.Id!.Value).ToList();
        foreach (var id in ids)
        {
            await WaitAsync(id, JobState.Failed);
        }

        Queue.Move(new HashSet<Guid> { ids[2] }, before: ids[0]);
        Assert.Equal([ids[2], ids[0], ids[1]], Queue.Jobs.Select(job => job.Id));

        _tools.Convert = (command, _) => Task.FromResult(FakeTools.Written(command));
        Queue.Retry(new HashSet<Guid> { ids[0] });
        Assert.Null((await WaitAsync(ids[0], JobState.Done)).Problem);
        await Queue.RemoveAsync(new HashSet<Guid>(ids));
        Assert.Empty(Queue.Jobs);
        Assert.True(File.Exists(OutputOf("a")));
    }

    [Fact]
    public async Task Without_ffmpeg_it_says_so_and_does_not_fall()
    {
        _tools.AreThere = false;
        Assert.Equal(ConvertProblem.ToolsMissing, (await WaitAsync(Queue.Add([Request("a")])[0].Id, JobState.Failed)).Problem);
        Assert.False((await _engine!.LookAtToolsAsync(TestContext.Current.CancellationToken)).IsReady);
    }

    [Fact]
    public async Task The_unexpected_fails_only_that_one()
    {
        _tools.Convert = (command, _) => command.Arguments[^1].Contains("a.mp4") ? throw new InvalidOperationException("boom") : Task.FromResult(FakeTools.Written(command));
        var added = Queue.Add([Request("a"), Request("b")]);
        Assert.Equal((ConvertProblem.Unexpected, "boom"), (await WaitAsync(added[0].Id, JobState.Failed)) is var failed ? (failed.Problem, failed.Detail) : default);
        await WaitAsync(added[1].Id, JobState.Done);
    }

    public async ValueTask DisposeAsync()
    {
        if (_engine is not null)
        {
            await _engine.DisposeAsync();
        }

        _dir.Dispose();
    }
}
