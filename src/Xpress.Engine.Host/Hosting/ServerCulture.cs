using System.Globalization;

namespace Xpress.Engine.Server.Hosting;

/// <summary>
/// El idioma del servidor. El engine habla inglés por defecto; la app es en español, así que se le
/// pide español (<see cref="EngineOptions.Culture"/>). No se toca la cultura del proceso: lo que se
/// valida sin engine se traduce con <see cref="CopyEngine.Describe(Exception)"/> o pidiendo el idioma.
/// </summary>
public static class ServerCulture
{
    public static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es");
}
