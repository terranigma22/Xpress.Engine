using System.Globalization;

namespace Xpress.Engine.Server.Hosting;

/// <summary>
/// El idioma del servidor. El engine habla inglés por defecto; la app es en español, así que se le
/// pide español (<see cref="EngineOptions.Culture"/>) y se fija también la cultura de interfaz de
/// los hilos, para lo que el engine valida sin estar creado.
/// </summary>
public static class ServerCulture
{
    public static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es");

    public static void Apply()
    {
        CultureInfo.DefaultThreadCurrentUICulture = Spanish;
        CultureInfo.CurrentUICulture = Spanish;
    }
}
