namespace Xpress.Engine.Index;

/// <summary>Cómo trabaja el índice.</summary>
internal sealed record IndexOptions
{
    /// <summary>Dónde se guarda lo leído, para tenerlo al arrancar.</summary>
    public required string Folder { get; init; }

    /// <summary>
    /// Espera a que en ese disco no se haga nada pesado: leerlo entero mientras se copia frena la copia. Se pregunta en cada carpeta. Por
    /// defecto, no espera.
    /// </summary>
    public Func<string, CancellationToken, Task> WaitQuiet { get; init; } = (_, _) => Task.CompletedTask;

    /// <summary>
    /// De ese disco (su raíz), alguien con permisos entrega la tabla de nombres y luego lo que cambia: no hace falta recorrerlo. Por defecto, de ninguno.
    /// </summary>
    public Func<string, bool> HasTable { get; init; } = _ => false;

    /// <summary>Cuánto se espera a que empiecen a entregar algo antes de leer el disco por carpetas. Por defecto, 30 segundos.</summary>
    public TimeSpan TablePatience { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Carpetas que se leen a la vez en un disco cuando alguien pide leerlo otra vez. Por defecto 4.</summary>
    public int Readers { get; init; } = 4;

    /// <summary>
    /// Un disco se lee una carpeta cada vez, y se descansa estas veces lo trabajado. Por defecto 2: el disco trabaja un tercio del tiempo. Con 0 no
    /// descansa.
    /// </summary>
    public double Rest { get; init; } = 2;

    /// <summary>Cada cuánto se mira si un disco se fue o volvió. Por defecto, 3 segundos.</summary>
    public TimeSpan LookEvery { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Cuánto pasa como mucho entre un cambio y guardarlo. Por defecto, un minuto.</summary>
    public TimeSpan SaveEvery { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Cuánto se juntan los cambios antes de mirar sus carpetas otra vez. Por defecto, 2 segundos.</summary>
    public TimeSpan UpdateEvery { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Donde el sistema no avisa de los cambios (un recurso de red), cada cuánto se lee entero. Por defecto, una hora.</summary>
    public TimeSpan RereadEvery { get; init; } = TimeSpan.FromHours(1);
}
