namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Puntos de observación de la E/S del engine. No es API: lo usan las pruebas para simular un disco
/// lento, un fallo de escritura o una desconexión en un momento exacto. La pieza de serie
/// (<see cref="NoEngineIo"/>) no hace nada.
/// </summary>
internal interface IEngineIo
{
    /// <summary>Antes de leer cada trozo del origen (ruta, tamaño).</summary>
    Task BeforeReadAsync(string path, int size);

    /// <summary>Al abrir cada fichero del origen en el lector compartido.</summary>
    void OnRead(string path);

    /// <summary>Antes de escribir cada bloque hacia un destino (destino, tamaño).</summary>
    Task BeforeWriteAsync(Target target, int size);

    /// <summary>Antes de borrar cada fichero desde el explorador.</summary>
    void OnDelete(string path);

    /// <summary>De forma síncrona, justo antes de empezar a copiar un fichero.</summary>
    void OnStarted(TransferInfo transfer);

    /// <summary>En cada tick de la telemetría; si lanza, el tick se salta sin matar el bucle.</summary>
    void OnTelemetryTick();
}

/// <summary>La pieza de serie: no observa nada.</summary>
internal sealed class NoEngineIo : IEngineIo
{
    public static NoEngineIo Instance { get; } = new();

    public Task BeforeReadAsync(string path, int size) => Task.CompletedTask;

    public void OnRead(string path)
    {
    }

    public Task BeforeWriteAsync(Target target, int size) => Task.CompletedTask;

    public void OnDelete(string path)
    {
    }

    public void OnStarted(TransferInfo transfer)
    {
    }

    public void OnTelemetryTick()
    {
    }
}
