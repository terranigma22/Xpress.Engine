using System.Globalization;
using Xpress.Engine.Copy;
using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Server;

/// <summary>
/// Modo demo (para pruebas, nunca se activa solo): frena la escritura o la lectura para poder ver con
/// calma lo que pasa (cambiar lector, pausas, ayudantes…). Se enchufa al crear el engine con la
/// costura de E/S interna (<see cref="IEngineIo"/>), la misma que usan los tests.
/// </summary>
public static class DemoMode
{
    /// <summary>
    /// Las piezas del engine para el modo demo, o null si no está activado.
    /// <para>XPRESS_DEMO_MBPS=15: la escritura de cada destino va a 15 MB/s.</para>
    /// <para>XPRESS_DEMO_READ_MBPS=20: cada lectura del origen va a 20 MB/s (un disco lento).</para>
    /// </summary>
    public static EngineServices? Services()
    {
        var write = Rate("XPRESS_DEMO_MBPS");
        var read = Rate("XPRESS_DEMO_READ_MBPS");
        if (write is null && read is null) return null;
        if (write is { } w) Console.WriteLine($"Modo demo: escritura limitada a {w} MB/s por destino");
        if (read is { } r) Console.WriteLine($"Modo demo: cada lectura limitada a {r} MB/s");
        return new EngineServices { Io = new SlowIo(read, write), RecycleBin = Platform.RecycleBin.Default };
    }

    private static double? Rate(string variable) =>
        double.TryParse(Environment.GetEnvironmentVariable(variable), CultureInfo.InvariantCulture, out var mbps) && mbps > 0 ? mbps : null;

    private static Task Delay(int bytes, double? mbps) =>
        mbps is { } rate ? Task.Delay(TimeSpan.FromSeconds(bytes / (rate * 1024 * 1024))) : Task.CompletedTask;

    /// <summary>Frena cada trozo leído o escrito a la velocidad pedida; lo demás no lo toca.</summary>
    private sealed class SlowIo(double? readMbps, double? writeMbps) : IEngineIo
    {
        public Task BeforeReadAsync(string path, int size) => Delay(size, readMbps);

        public void OnRead(string path)
        {
        }

        public Task BeforeWriteAsync(Target target, int size) => Delay(size, writeMbps);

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
}
