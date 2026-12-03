using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Xpress.Engine.Copy.Internal;

/// <summary>Reparte cada evento a todos los suscriptores. Un suscriptor lento pierde los más viejos.</summary>
internal sealed class EventHub
{
    private readonly Lock _sync = new();
    private readonly List<Channel<CopyEvent>> _subscribers = [];

    public void Publish(CopyEvent e)
    {
        lock (_sync)
        {
            foreach (var subscriber in _subscribers)
                subscriber.Writer.TryWrite(e);
        }
    }

    public async IAsyncEnumerable<CopyEvent> Subscribe([EnumeratorCancellation] CancellationToken ct = default)
    {
        var channel = Channel.CreateBounded<CopyEvent>(new BoundedChannelOptions(10_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        lock (_sync) _subscribers.Add(channel);
        try
        {
            await foreach (var e in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return e;
        }
        finally
        {
            lock (_sync) _subscribers.Remove(channel);
        }
    }

    public void Complete()
    {
        lock (_sync)
        {
            foreach (var subscriber in _subscribers)
                subscriber.Writer.TryComplete();
        }
    }
}
