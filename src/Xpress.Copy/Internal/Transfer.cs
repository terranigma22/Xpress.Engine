namespace Xpress.Copy.Internal;

internal enum TransferState { Pending, Running, Completed, Skipped, Failed, Cancelled }

/// <summary>Un fichero hacia un destino. Su estado solo se cambia bajo <see cref="CopyEngine.Sync"/>.</summary>
internal sealed class Transfer
{
    private long _bytesWritten;

    public Transfer(long id, CopyJob job, Target target, Source source, SourceFile file, string destinationPath)
    {
        Id = id;
        Job = job;
        Target = target;
        Source = source;
        File = file;
        DestinationPath = destinationPath;
        Info = new TransferInfo(id, job.Id, target.Id, file.FullPath, destinationPath, file.Length);
    }

    public long Id { get; }
    public CopyJob Job { get; }
    public Target Target { get; }
    public Source Source { get; }
    public SourceFile File { get; }
    public string DestinationPath { get; }
    public TransferInfo Info { get; }

    public TransferState State { get; set; } = TransferState.Pending;
    public int Attempts { get; set; }

    /// <summary>Se cancela cuando el usuario cancela este fichero o el trabajo.</summary>
    public CancellationTokenSource Cts { get; } = new();

    public long BytesWritten => Interlocked.Read(ref _bytesWritten);
    public void AddBytes(long bytes) => Interlocked.Add(ref _bytesWritten, bytes);
    public long ResetBytes() => Interlocked.Exchange(ref _bytesWritten, 0);

    public bool IsTerminal => State is TransferState.Completed or TransferState.Skipped
        or TransferState.Failed or TransferState.Cancelled;
}
