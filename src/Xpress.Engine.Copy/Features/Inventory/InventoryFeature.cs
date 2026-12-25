using Xpress.Engine.Copy.Core;
using Xpress.Engine.Copy.Features.Admission;
using Xpress.Engine.Copy.Features.Progress;
using Xpress.Engine.Copy.Features.Session;
using Xpress.Engine.Copy.Features.Sync;
using Xpress.Engine.Copy.Features.Transfers;

namespace Xpress.Engine.Copy.Features.Inventory;

/// <summary>
/// Apunta en cada destino lo que va hacia él, lo que llega y lo que deja de estar (<see cref="TargetContents"/>). Es la
/// única que lo apunta, y la que avisa de una entrega y de que algo ya no está.
/// </summary>
internal sealed class InventoryFeature(TargetRegistry targets)
{
    public void Register(Routes routes)
    {
        routes.Fact<FilesAdmitted>((f, _) =>
        {
            foreach (var file in f.Files.Where(x => x.Skip == ReasonCode.AlreadyThere))
            {
                Of(file.Target)?.Deliver(new KnownFile(file.Relative, file.Source.FullPath, file.Source.Length, file.Source.LastWriteUtc, f.Job, file.Source.Drop, KnownState.Delivered));
            }
        });
        routes.Fact<TransfersQueued>((f, _) =>
        {
            foreach (var q in f.Transfers)
            {
                Of(q.Transfer.TargetId)?.Expect(new KnownFile(q.Relative, q.Transfer.SourcePath, q.Transfer.Length, q.LastWriteUtc, q.Transfer.JobId, q.Drop, KnownState.Open, q.Transfer.Id));
            }
        });
        routes.Fact<TransferResized>((f, _) =>
        {
            if (targets.RootOf(f.Transfer.TargetId) is { } root)
            {
                Of(f.Transfer.TargetId)?.Resize(DevicePath.Relative(root, f.Transfer.DestinationPath), f.Transfer.Id, f.Transfer.Length);
            }
        });
        routes.Fact<TransferEnded>(OnEnded);
        routes.Fact<PhotoTaken>((f, _) =>
        {
            foreach (var (id, target) in targets.All)
            {
                f.Draft.Of(id).Files = target.Contents.Counts;
            }
        });
        routes.Fact<TargetSynced>((f, turn) =>
        {
            if (Of(f.Outcome.Target) is { } contents)
            {
                Tell(f.Outcome.Target, contents.Report(f.Outcome.Deleted.Select(d => d.Path), f.Outcome.Moved), ChangedBy.Job, turn);
            }
        });
        routes.Fact<TargetRestored>((f, _) =>
        {
            foreach (var path in f.Saved.CopiedAndGone ?? [])
            {
                Of(f.Target)?.FirstCopy(path);
            }
        });
        routes.Fact<Collecting>((f, _) =>
        {
            foreach (var (id, target) in targets.All)
            {
                (f.Draft.Of(id).Delivered, f.Draft.Of(id).CopiedAndGone) =
                    ([.. target.Contents.Delivered.Select(d => new SavedFile(d.Source, d.Relative, d.Length, d.LastWriteUtc))], target.Contents.CopiedAndGone());
            }
        });
        routes.Request<GetSources, IReadOnlyList<(string, string)>>((r, _) => [.. Delivered(r.Target).Select(d => (d.Relative, d.Source))]);
        routes.Request<GetPresent, IReadOnlyList<Present>>((r, _) =>
        {
            var wanted = r.Items?.ToHashSet(Paths.Comparer);
            return [.. Delivered(r.Target).Where(d => wanted is null || Paths.IsAt(wanted.Contains, d.Relative)).Select(d => new Present(d.Relative, d.Version))];
        });
        routes.Request<ReportDisk, InventoryTotals>((r, turn) =>
        {
            if (Of(r.Target) is { } contents)
            {
                Tell(r.Target, contents.Report([.. r.Gone.Select(g => (g.Relative, g.Version))], [.. r.Moved.Select(m => (m.What.Relative, m.What.Version, m.To))]), r.By, turn);
                turn.Publish(new DiskChecked(r.Target));
            }

            return Totals(r.Target);
        });
        routes.Command<NoteOutside>((c, turn) =>
        {
            if (Of(c.Target) is { } contents)
            {
                turn.Publish(new ChangedOutside(c.Target, [.. c.Gone.Where(g => contents.At(g.Path)?.State != KnownState.Delivered)], c.Arrived));
            }
        });
        routes.Request<ForgetDelivered, int>(Forget);
        routes.Request<GetInventory, InventoryTotals>((r, _) => Totals(r.Target));
        routes.Request<GetDelivered, IReadOnlyList<string>>((r, _) => [.. Delivered(r.Target).Select(d => d.Relative).Order(Paths.Comparer)]);
    }

    private TargetContents? Of(TargetId id) => targets.Find(id)?.Contents;

    private IEnumerable<KnownFile> Delivered(TargetId id) => Of(id)?.Delivered ?? [];

    private InventoryTotals Totals(TargetId id) => Of(id)?.Counts is { } counts ? new(counts.FilesDone, counts.BytesDone) : new(0, 0);

    private int Forget(ForgetDelivered request, Turn turn)
    {
        if (Of(request.Target) is not { } contents)
        {
            return 0;
        }

        var wanted = request.Items.ToHashSet(Paths.Comparer);
        // Si se está copiando otra vez a esa ruta, manda la copia.
        List<string> gone = [.. contents.Delivered.Where(d => Paths.IsAt(wanted.Contains, d.Relative) && contents.At(d.Relative)?.State == KnownState.Delivered).Select(d => d.Relative)];
        Tell(request.Target, contents.Report(gone, []), ChangedBy.Others, turn);
        return gone.Count;
    }

    private static void Tell(TargetId target, (IReadOnlyList<SyncFile> Gone, IReadOnlyList<SyncMove> Moved) changed, ChangedBy by, Turn turn)
    {
        if (changed.Gone.Count + changed.Moved.Count > 0)
        {
            turn.Publish(new DeliveredChanged(target, changed.Gone, changed.Moved, by));
        }
    }

    private void OnEnded(TransferEnded fact, Turn turn)
    {
        var info = fact.Transfer;
        if (Of(info.TargetId) is not { } contents)
        {
            return;
        }

        var file = new KnownFile(fact.Relative, info.SourcePath, info.Length, fact.LastWriteUtc, info.JobId, null, KnownState.Open, info.Id);
        if (!fact.IsOnTarget)
        {
            if (fact.Ending is Ending.Failed or Ending.NoRoom)
            {
                contents.Outside(file);
            }
            else
            {
                contents.Drop(fact.Relative, info.Id);
            }

            return;
        }
        contents.Deliver(file);
        if (fact.Ending != Ending.Completed)
        {
            return;
        }

        var first = contents.FirstCopy(fact.Relative);
        // Sin tirada, viene de una sesión guardada: ya se entregó entonces.
        if (info.JobId != default)
        {
            turn.Publish(new FileDelivered(info, fact.Relative, IsRecopy: !first));
        }
    }
}
