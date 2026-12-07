namespace Xpress.Engine.Server.Services;

/// <summary>Un borrado en curso: lo último que contó el engine.</summary>
public sealed class DeleteJob : IProgress<DeleteProgress>
{
    private DeleteProgress? _last;

    public DeleteProgress? Last => Volatile.Read(ref _last);

    public void Report(DeleteProgress value) => Volatile.Write(ref _last, value);
}
