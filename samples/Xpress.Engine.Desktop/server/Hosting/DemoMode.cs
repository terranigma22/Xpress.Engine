using System.Globalization;
using System.Reflection;

namespace Xpress.Engine.Server.Hosting;

/// <summary>
/// Modo demo (para pruebas, nunca se activa solo): frena la escritura o la lectura para poder ver con
/// calma lo que pasa (cambiar lector, pausas, ayudantes…). Usa los ganchos internos de los tests.
/// </summary>
public static class DemoMode
{
    public static void Apply(CopyEngine engine)
    {
        // XPRESS_DEMO_MBPS=15: la escritura de cada destino va a 15 MB/s.
        if (Rate("XPRESS_DEMO_MBPS") is { } write)
        {
            Hook(engine, "TestBeforeWrite", (Func<Target, int, Task>)((_, bytes) => Delay(bytes, write)));
            Console.WriteLine($"Modo demo: escritura limitada a {write} MB/s por destino");
        }
        // XPRESS_DEMO_READ_MBPS=20: cada lectura del origen va a 20 MB/s (un disco lento).
        if (Rate("XPRESS_DEMO_READ_MBPS") is { } read)
        {
            Hook(engine, "TestBeforeRead", (Func<string, int, Task>)((_, bytes) => Delay(bytes, read)));
            Console.WriteLine($"Modo demo: cada lectura limitada a {read} MB/s");
        }
    }

    private static double? Rate(string variable) =>
        double.TryParse(Environment.GetEnvironmentVariable(variable), CultureInfo.InvariantCulture, out var mbps) && mbps > 0 ? mbps : null;

    private static Task Delay(int bytes, double mbps) => Task.Delay(TimeSpan.FromSeconds(bytes / (mbps * 1024 * 1024)));

    private static void Hook(CopyEngine engine, string property, object hook) =>
        typeof(CopyEngine).GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(engine, hook);
}
