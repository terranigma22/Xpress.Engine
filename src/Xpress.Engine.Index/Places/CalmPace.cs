namespace Xpress.Engine.Index.Places;

/// <summary>El paso con el que se repasa un disco que ya se conoce: trabaja un poco y lo deja descansar, para que no se pase minutos al cien por cien.</summary>
/// <param name="rest">Cuántas veces lo trabajado se descansa.</param>
internal sealed class CalmPace(double rest)
{
    /// <summary>Se descansa al juntar esto, y no en cada carpeta: la espera más corta de Windows es más larga que leer una.</summary>
    private static readonly TimeSpan _stretch = TimeSpan.FromMilliseconds(100);

    private TimeSpan _worked;

    /// <summary>Apunta lo que se acaba de trabajar y dice cuánto toca descansar ahora; casi siempre, nada.</summary>
    public TimeSpan After(TimeSpan work)
    {
        _worked += work;
        if (_worked < _stretch)
        {
            return TimeSpan.Zero;
        }

        var pause = _worked * rest;
        _worked = TimeSpan.Zero;
        return pause;
    }
}
