using Xpress.Engine.Convert.Tools;

namespace Xpress.Engine.Convert.Jobs;

/// <summary>
/// Los trabajos, en orden, y cuántos van a la vez. Empieza el siguiente en cuanto hay hueco: nadie mira cada poco. Lo que se corta de golpe (un
/// apagón, cerrar) vuelve a empezar solo la próxima vez.
/// </summary>
internal sealed class JobQueue : IAsyncDisposable
{
    private readonly JobRunner _runner;
    private readonly JobStore _store;
    private readonly TimeProvider _time;
    private readonly Lock _sync = new();
    private readonly List<Job> _jobs;
    private ConvertSettings _settings;
    private bool _isClosed;

    public JobQueue(JobRunner runner, JobStore store, TimeProvider time)
    {
        (_runner, _store, _time) = (runner, store, time);
        var saved = store.Read();
        _settings = saved.Settings;
        _jobs = [.. saved.Jobs.Select(job => new Job(job))];
        foreach (var job in _jobs.Where(job => !job.IsEnded))
        {
            JobRunner.Forget(job.Now.Request.Output + JobRunner.Unfinished);
            job.Now = Again(job.Now) with { State = job.Now.State == JobState.Paused ? JobState.Paused : JobState.Waiting };
        }
    }

    public ConvertSettings Settings
    {
        get
        {
            lock (_sync)
            {
                return _settings;
            }
        }
    }

    /// <summary>Todos, en su orden.</summary>
    public IReadOnlyList<ConvertJob> Jobs
    {
        get
        {
            lock (_sync)
            {
                return [.. _jobs.Select(job => job.Now)];
            }
        }
    }

    /// <summary>Arranca lo que quedó de la vez anterior.</summary>
    public void Start() => Change(() => { });

    public void Change(ConvertSettings settings) => Change(() =>
    {
        _settings = settings with { Parallel = Math.Clamp(settings.Parallel, 1, ConvertSettings.MostParallel) };
        foreach (var job in _jobs)
        {
            job.Run?.Brake.Set(_settings.IsPaused || job.Now.State is JobState.Paused or JobState.Waiting);
        }
    });

    /// <summary>Al final de la cola. Dos trabajos nunca escriben el mismo fichero.</summary>
    public IReadOnlyList<AddedJob> Add(IEnumerable<ConvertRequest> requests)
    {
        List<AddedJob> added = [];
        Change(() => added.AddRange(requests.Select(AddOne)));
        return added;
    }

    private AddedJob AddOne(ConvertRequest request)
    {
        if (Paths.AreSame(request.Source, request.Output))
        {
            return new AddedJob(request.Source, null, ConvertProblem.OutputIsSource);
        }

        if (_jobs.Any(job => !job.IsEnded && Paths.AreSame(job.Now.Request.Output, request.Output)))
        {
            return new AddedJob(request.Source, null, ConvertProblem.OutputTaken);
        }

        var id = Guid.NewGuid();
        _jobs.Add(new Job(Again(new ConvertJob(
            id, request, JobState.Waiting, 0, null, null, null, null, null, null, null, null, null, _time.GetUtcNow(), null, null))));
        return new AddedJob(request.Source, id);
    }

    /// <summary>Lo que va, se para tal como está; lo que espera, se salta.</summary>
    public void Pause(IReadOnlySet<Guid> ids) => Change(() =>
    {
        foreach (var job in Chosen(ids).Where(job => job.Now.State is JobState.Waiting or JobState.Converting))
        {
            job.Now = job.Now with { State = JobState.Paused, Speed = null, SecondsLeft = null };
            job.Run?.Brake.Set(true);
        }
    });

    /// <summary>Vuelve a esperar su turno; al llegarle, sigue por donde iba.</summary>
    public void Resume(IReadOnlySet<Guid> ids) => Change(() =>
    {
        foreach (var job in Chosen(ids).Where(job => job.Now.State == JobState.Paused))
        {
            job.Now = job.Now with { State = JobState.Waiting };
        }
    });

    /// <summary>Vuelve cuando ya no queda nada suyo: ni el proceso ni el fichero a medias.</summary>
    public async Task CancelAsync(IReadOnlySet<Guid> ids)
    {
        List<Job.Running> running = [];
        Change(() =>
        {
            foreach (var job in Chosen(ids).Where(job => !job.IsEnded))
            {
                if (job.Run is { } run)
                {
                    running.Add(run);
                }
                else
                {
                    job.Now = job.Now with { State = JobState.Cancelled, EndedAt = _time.GetUtcNow() };
                }
            }
        });
        await StopAsync(running).ConfigureAwait(false);
    }

    /// <summary>Lo que falló o se canceló, otra vez a la cola.</summary>
    public void Retry(IReadOnlySet<Guid> ids) => Change(() =>
    {
        foreach (var job in Chosen(ids).Where(job => job.Run is null && job.Now.State is JobState.Failed or JobState.Cancelled).ToList())
        {
            if (!_jobs.Any(other => other != job && !other.IsEnded && Paths.AreSame(other.Now.Request.Output, job.Now.Request.Output)))
            {
                job.Now = Again(job.Now);
            }
        }
    });

    /// <summary>Los quita de la lista; los que iban, se cancelan antes. Lo ya convertido no se toca.</summary>
    public async Task RemoveAsync(IReadOnlySet<Guid> ids)
    {
        await CancelAsync(ids).ConfigureAwait(false);
        Change(() => _jobs.RemoveAll(job => ids.Contains(job.Now.Id) && job.Run is null));
    }

    /// <summary>Los pone juntos delante de otro; sin él, al final.</summary>
    public void Move(IReadOnlySet<Guid> ids, Guid? before) => Change(() =>
    {
        var moved = Chosen(ids).ToList();
        _jobs.RemoveAll(moved.Contains);
        var at = _jobs.FindIndex(job => job.Now.Id == before);
        _jobs.InsertRange(at < 0 ? _jobs.Count : at, moved);
    });

    private IEnumerable<Job> Chosen(IReadOnlySet<Guid> ids) => _jobs.Where(job => ids.Contains(job.Now.Id));

    private static ConvertJob Again(ConvertJob job) => job with
    {
        State = JobState.Waiting,
        Progress = 0,
        Speed = null,
        SecondsLeft = null,
        OutputLength = null,
        Acceleration = null,
        Problem = null,
        Detail = null,
        StartedAt = null,
        EndedAt = null,
        Took = null,
    };

    /// <summary>Todo lo que cambia la cola pasa por aquí: se cambia, se guarda y se llenan los huecos.</summary>
    private void Change(Action change)
    {
        lock (_sync)
        {
            change();
            Fill();
            _store.Save(new SavedQueue(_settings, [.. _jobs.Select(job => job.Now)]));
        }
    }

    private void Fill()
    {
        if (_isClosed || _settings.IsPaused)
        {
            return;
        }
        // Uno parado a mano deja su hueco: si no, con dos parados no avanzaría nada.
        var free = _settings.Parallel - _jobs.Count(job => job.Now.State is JobState.Converting or JobState.Checking);
        foreach (var job in _jobs.Where(job => job.Now.State == JobState.Waiting).Take(Math.Max(0, free)).ToList())
        {
            if (job.Run is { } halfway)
            {
                job.Now = job.Now with { State = JobState.Converting };
                halfway.Brake.Set(false);
                continue;
            }

            job.Run = new Job.Running(new CancellationTokenSource(), new Brake(_time), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            job.Now = job.Now with { State = JobState.Converting, StartedAt = _time.GetUtcNow() };
            var run = job.Run;
            _ = Task.Run(() => RunAsync(job, run));   // se espera por su Ended
        }
    }

    private async Task RunAsync(Job job, Job.Running run)
    {
        Outcome? outcome = null;
        try
        {
            outcome = await _runner.RunAsync(job.Now.Request, new Listener(this, job), run.Brake, run.Cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }   // null: se canceló
        finally
        {
            Change(() => End(job, outcome));
            run.Ended.SetResult();
        }
    }

    private void End(Job job, Outcome? outcome)
    {
        var took = job.Run?.Brake.Worked.TotalSeconds;
        job.Run = null;
        // Al cerrar se corta, no se cancela: la próxima vez empieza otra vez.
        if (outcome is null && _isClosed)
        {
            job.Now = Again(job.Now) with { State = job.Now.State == JobState.Paused ? JobState.Paused : JobState.Waiting };
            return;
        }

        job.Now = job.Now with
        {
            State = outcome is null ? JobState.Cancelled : outcome.Problem is null ? JobState.Done : JobState.Failed,
            Progress = outcome is { Problem: null } ? 1 : job.Now.Progress,
            Speed = null,
            SecondsLeft = null,
            OutputLength = outcome?.OutputLength,
            Acceleration = outcome?.Acceleration ?? job.Now.Acceleration,
            Problem = outcome?.Problem,
            Detail = outcome?.Detail,
            EndedAt = _time.GetUtcNow(),
            Took = took,
        };
    }

    private static async Task StopAsync(IReadOnlyList<Job.Running> running)
    {
        // Fuera del candado: cancelar puede seguir con lo que esperaba aquí mismo.
        foreach (var run in running)
        {
            await run.Cancel.CancelAsync().ConfigureAwait(false);
        }

        await Task.WhenAll(running.Select(run => run.Ended.Task)).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        List<Job.Running> running;
        lock (_sync)
        {
            _isClosed = true;
            running = [.. _jobs.Select(job => job.Run).OfType<Job.Running>()];
        }

        await StopAsync(running).ConfigureAwait(false);
        await _store.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>Lo que va contando un trabajo: se apunta en su foto, sin guardarlo en el disco.</summary>
    private sealed class Listener(JobQueue queue, Job job) : IJobListener
    {
        public void Known(MediaFile media, SizeEstimate? estimate, Acceleration acceleration) => Tell(now =>
            now with { Length = media.Length, Seconds = media.Seconds, Estimate = estimate, Acceleration = acceleration, Progress = 0 });

        public void Advanced(Advance advance) => Tell(now =>
            now.State == JobState.Converting ? now with { Progress = advance.Done, Speed = advance.Speed, SecondsLeft = advance.SecondsLeft } : now with { Progress = advance.Done });

        public void Checking() => Tell(now => now with { State = JobState.Checking, Progress = 1, Speed = null, SecondsLeft = null });

        private void Tell(Func<ConvertJob, ConvertJob> change)
        {
            lock (queue._sync)
            {
                job.Now = change(job.Now) with { Took = job.Run?.Brake.Worked.TotalSeconds };
            }
        }
    }
}
