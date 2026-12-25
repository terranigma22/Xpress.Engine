using Xpress.Engine.Index.Names;

namespace Xpress.Engine.Index.Places;

/// <summary>Lo que entregan de un disco desde fuera.</summary>
/// <param name="Table">Todos sus nombres; null si solo son cambios.</param>
/// <param name="Folders">Las carpetas que cambiaron, desde la raíz.</param>
/// <param name="Stamp">Hasta dónde llega.</param>
internal sealed record Delivery(NameStore? Table, IReadOnlyCollection<string> Folders, string Stamp);

/// <summary>El buzón de un sitio: aquí dice qué necesita y aquí se lo dejan. Quien entrega y quien recoge no se esperan.</summary>
/// <param name="arrived">Se llama cuando hay algo que recoger.</param>
internal sealed class Deliveries(Action arrived)
{
    private readonly Lock _sync = new();
    private PlaceNeed _need;
    private bool _isComing;
    private Delivery? _given;

    public PlaceNeed Need
    {
        get
        {
            lock (_sync)
            {
                return _isComing || _given is not null ? PlaceNeed.Nothing : _need;
            }
        }
    }

    /// <summary>Alguien empieza a entregar: mientras dure no se pide a nadie más, tarde lo que tarde. False si ya hay otra entrega.</summary>
    public bool Begin()
    {
        lock (_sync)
        {
            if (_isComing || _given is not null)
            {
                return false;
            }

            return _isComing = true;
        }
    }

    /// <summary>Acaba lo que empezó <see cref="Begin"/>.</summary>
    /// <param name="delivery">Null si no se pudo.</param>
    public void End(Delivery? delivery)
    {
        lock (_sync)
        {
            (_isComing, _given) = (false, delivery);
        }

        arrived();
    }

    /// <summary>Lo que hayan dejado, o null.</summary>
    public Delivery? Take()
    {
        lock (_sync)
        {
            var given = _given;
            _given = null;
            return given;
        }
    }

    /// <summary>Pide algo y espera a que llegue. Null si nadie empieza a traerlo en <paramref name="patience"/>.</summary>
    /// <param name="wait">Cómo se espera un rato: vuelve antes si llega algo.</param>
    public async Task<Delivery?> AskAsync(PlaceNeed need, TimeSpan patience, Func<Task> wait)
    {
        Want(need);
        try
        {
            var since = DateTimeOffset.UtcNow;
            while (true)
            {
                if (Take() is { } given)
                {
                    return given;
                }

                if (IsComing)
                {
                    since = DateTimeOffset.UtcNow;
                }
                else if (DateTimeOffset.UtcNow - since > patience)
                {
                    return null;
                }

                await wait().ConfigureAwait(false);
            }
        }
        finally
        {
            Want(PlaceNeed.Nothing);
        }
    }

    private bool IsComing
    {
        get
        {
            lock (_sync)
            {
                return _isComing;
            }
        }
    }

    private void Want(PlaceNeed need)
    {
        lock (_sync)
        {
            _need = need;
        }
    }
}
