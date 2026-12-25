using Xpress.Engine.Copy.Core;
using Xpress.Engine.Copy.Features.Changes;
using Xpress.Engine.Copy.Features.Connection;
using Xpress.Engine.Copy.Features.Inventory;
using Xpress.Engine.Copy.Features.Jobs;
using Xpress.Engine.Copy.Features.Planning;
using Xpress.Engine.Copy.Features.Progress;
using Xpress.Engine.Copy.Features.Readers;
using Xpress.Engine.Copy.Features.Session;
using Xpress.Engine.Copy.Features.Targets;
using Xpress.Engine.Copy.Features.Transfers;
using Xpress.Engine.Copy.Features.WorkList;

namespace Xpress.Engine.Copy.Features.NoRoom;

/// <summary>
/// «No caben»: sabe el espacio de cada destino y corta en orden lo que no cabe de cada lote que entra
/// (<see cref="NoRoomRules"/>). Lo cortado espera en la lista de su destino, que no es un fallo, y vuelve a
/// planificarse a mano o solo, cuando cabe el primero.
/// </summary>
internal sealed class NoRoomFeature(TargetRegistry targets, EngineTimings timings, JobIds ids)
{
    private readonly HashSet<TargetId> _cut = [];
    private long _cutScan = -1;
    private int _entering;   // lotes planificados que aún no han entrado
    private bool _scheduled;

    public void Register(Routes routes)
    {
        routes.Fact<TargetRegistered>((f, turn) =>
        {
            if (f.Online)
            {
                On(f.Id, t => Look(t, turn));
            }
        });
        routes.Fact<PhotoTaken>((f, _) =>
        {
            foreach (var (id, t) in targets.All)
            {
                f.Draft.Of(id).Room = new RoomInfo(t.IsConnected ? t.Room.Free : null, t.Room.EntryCount, t.Room.EntryBytes);
            }
        });
        routes.Fact<TargetCameBack>((f, turn) => On(f.Target, t => Look(t, turn)));
        routes.Fact<SessionRenewed>((f, _) => On(f.Target, t => t.Room.Clear()));

        routes.Fact<FilesPlanned>((_, _) => _entering++);
        routes.Fact<RoomWanted>(OnWanted);
        routes.Fact<CutDue>(OnCut);
        routes.Fact<ChangeEnded>((f, turn) => On(f.Target, t => Look(t, turn)));        // pudo dejar sitio
        routes.Fact<DiskChecked>((f, turn) => On(f.Target, t => Look(t, turn)));        // borraron o movieron algo, también otro programa
        routes.Fact<ChangedOutside>((f, turn) => On(f.Target, t => Look(t, turn)));
        routes.Command<FreeMeasured>(OnMeasured);
        routes.Fact<FilesTaken>(OnTaken);
        routes.Command<MeasureDue>(OnDue);

        routes.Fact<TransfersQueued>((f, _) =>
        {
            foreach (var queued in f.Transfers)
            {
                On(queued.Transfer.TargetId, t => t.Room.RemovePath(queued.Relative));   // ya va hacia ahí
            }
        });
        routes.Fact<TransferStarted>((f, _) => On(f.Transfer.TargetId, t => t.Room.Started(f.Transfer.Id)));
        routes.Fact<AttemptFailed>((f, _) => On(f.Transfer.TargetId, t => t.Room.Stopped(f.Transfer.Id)));
        routes.Fact<TransferRequeued>((f, _) =>
        {
            if (f.From == 0)
            {
                On(f.Transfer.TargetId, t => t.Room.Stopped(f.Transfer.Id));   // si no, su parcial sigue ahí
            }
        });
        routes.Fact<TransferEnded>(OnEnded);
        routes.Fact<WorkRemoved>((f, _) =>
        {
            foreach (var target in targets.All.Values)
            {
                foreach (var id in f.Ids)
                {
                    target.Room.Remove(id);
                }
            }
        });

        routes.Fact<Collecting>((f, _) =>
        {
            foreach (var (id, target) in targets.All)
            {
                f.Draft.Of(id).NoRoom = target.Room.ToSave();
            }
        });
        routes.Fact<CollectingReads>((f, _) =>
            f.Draft.AddLater(targets.All.Values.SelectMany(t => t.Room.Entries).Select(e => new WantedFile(e.Source, e.Length, null))));
        routes.Fact<SourceSwitched>((f, _) =>
        {
            foreach (var entry in targets.All.Values.SelectMany(t => t.Room.Entries))
            {
                if (f.Files.TryGetValue(entry.Source, out var there))
                {
                    entry.Source = there.FullPath;
                }
            }
        });
        routes.Request<GetNoRoom, IReadOnlyList<NoRoomItem>>((r, _) => targets.Find(r.Target) is { } t
            ? [.. t.Room.Listed.Select(e => new NoRoomItem(e.Id, e.Relative, e.Source, e.Length))] : []);
        routes.Request<RequeueNoRoom, bool>((r, turn) => targets.Find(r.Target) is { } t && Requeue(t, r.Job, auto: false, turn, r.Only));
        routes.Request<ClearNoRoom, int>(OnClear);
    }

    private void On(TargetId id, Action<Target> change)
    {
        if (targets.Find(id) is { } target)
        {
            change(target);
        }
    }

    // ───────── lo que va a entrar ─────────

    private void OnWanted(RoomWanted wanted, Turn turn)
    {
        List<FreeLook> looks = [.. wanted.Targets.Where(id => targets.IsConnected(id))
            .Select(id => new FreeLook(id, targets.RootOf(id)!, targets.Find(id)!.Room.Epoch))];
        if (looks.Count == 0)
        {
            turn.Publish(new RoomKnown(wanted.Ticket));
        }
        else
        {
            turn.Run(new MeasureFree(wanted.Ticket, looks));
        }
    }

    private void OnMeasured(FreeMeasured measured, Turn turn)
    {
        foreach (var (look, bytes) in measured.Free)
        {
            On(look.Target, t => t.Room.Measured(bytes, look.Epoch));
        }

        if (measured.Ticket is { } ticket)
        {
            turn.Publish(new RoomKnown(ticket));
        }

        foreach (var (look, _) in measured.Free)
        {
            On(look.Target, t => AutoRequeue(t, turn));
        }

        Schedule(turn);
    }

    private void OnCut(CutDue due, Turn turn)
    {
        var plan = due.Plan;
        if (_cutScan != plan.Scan)
        {
            _cutScan = plan.Scan;
            _cut.Clear();
        }
        var files = NoRoomRules.Admit(plan.Files, id => targets.Find(id)?.RoomLeft, targets.IsGoingTo, _cut);
        turn.Publish(new PlanCut(plan with { Files = files }));
        foreach (var group in files.Where(f => f.Skip == ReasonCode.NoRoom).GroupBy(f => f.Target))
        {
            turn.Publish(new NoRoomCut(plan.Job, group.Key, group.Count(), group.Sum(f => f.Source.Length)));
        }
    }

    private void OnTaken(FilesTaken taken, Turn turn)
    {
        _entering--;
        // Lo que se volvía a planificar y ni se encoló ni sigue sin caber (su origen ya no está): sale.
        if (taken.Last)
        {
            foreach (var (id, target) in targets.All)
            {
                var left = target.Room.HasEntries ? target.Room.LeftBy(taken.Job) : [];
                if (left.Count == 0)
                {
                    continue;
                }

                foreach (var entry in left)
                {
                    target.Room.Remove(entry.Id);
                }

                turn.Publish(new NoRoomDropped(id, [.. left.Select(e => e.Id)]));
            }
        }
        Schedule(turn);
    }

    private void OnEnded(TransferEnded ended, Turn turn) => On(ended.Transfer.TargetId, t =>
    {
        t.Room.Stopped(ended.Transfer.Id);
        if (ended is { Ending: Ending.Completed, WasQueued: true })
        {
            t.Room.Written(ended.Transfer.Length);
        }

        if (ended.Ending == Ending.NoRoom)
        {
            t.Room.Add(new NoRoomEntry(ended.Transfer.Id, ended.Relative, ended.Transfer.SourcePath, ended.Transfer.Length));
        }
        else if (ended.IsAlreadyThere)
        {
            t.Room.RemovePath(ended.Relative);
        }
        else if (ended.WasQueued && t.Work.IsEmpty)
        {
            Look(t, turn);   // sin trabajo: lo que diga el disco es exacto
        }
    });

    // ───────── volver a planificar ─────────

    /// <summary>Se mira el espacio ya: es lo que se enseña, y puede haber sitio para lo que espera.</summary>
    private static void Look(Target target, Turn turn)
    {
        if (target.IsConnected)
        {
            turn.Run(new MeasureFree(null, [new FreeLook(target.Id, target.Device.Root, target.Room.Epoch)]));
        }
    }

    private void Schedule(Turn turn)
    {
        if (_scheduled || !targets.All.Values.Any(t => t.IsConnected))
        {
            return;
        }

        _scheduled = true;
        turn.After(timings.FreeSpaceInterval, new MeasureDue());
    }

    private void OnDue(MeasureDue due, Turn turn)
    {
        _scheduled = false;
        foreach (var target in targets.All.Values)
        {
            Look(target, turn);
        }

        Schedule(turn);
    }

    /// <summary>
    /// Si ya cabe el primero, vuelve toda la lista: el plan la corta otra vez en orden. Si no, no se toca.
    /// Con algo aún por entrar, se espera: puede llevarse ese sitio.
    /// </summary>
    private void AutoRequeue(Target target, Turn turn)
    {
        if (!target.Config.AutoRequeueNoRoom || !target.IsConnected || _entering > 0)
        {
            return;
        }

        if (target.Room.Listed.FirstOrDefault() is { } first && target.RoomLeft is { } room && first.Length <= room)
        {
            Requeue(target, ids.Next(), auto: true, turn);
        }
    }

    /// <param name="only">Solo estos, en el orden de la lista (null: todos).</param>
    private static bool Requeue(Target target, JobId job, bool auto, Turn turn, IReadOnlyCollection<TransferId>? only = null)
    {
        List<NoRoomEntry> entries = [.. target.Room.Listed.Where(e => only?.Contains(e.Id) != false)];
        if (entries.Count == 0)
        {
            return false;
        }

        foreach (var entry in entries)
        {
            entry.Requeuing = job;
        }

        turn.Publish(new FixedToPlan(job, [target.Id], [.. entries.Select(e => new FixedFile(e.Source, e.Relative))], new CopyOptions()));
        turn.Publish(new Requeued(job, target.Id, entries.Count, entries.Sum(e => e.Length), auto));
        return true;
    }

    private int OnClear(ClearNoRoom request, Turn turn)
    {
        if (targets.Find(request.Target) is not { } target)
        {
            return 0;
        }

        List<TransferId> ids = [.. target.Room.Listed.Select(e => e.Id)];
        if (ids.Count == 0)
        {
            return 0;
        }

        foreach (var id in ids)
        {
            target.Room.Remove(id);
        }

        turn.Publish(new NoRoomDropped(request.Target, ids));
        return ids.Count;
    }
}
