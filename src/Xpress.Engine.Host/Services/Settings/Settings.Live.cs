namespace Xpress.Engine.Host.Services;

// La página en vivo para los clientes (ver Live/LiveServer.cs). Apagada por defecto; enseña el
// nombre del fichero que se copia (sin carpetas), salvo que el cliente lo apague por la API.
public sealed partial class Settings
{
    public bool LiveEnabled { get; set; }
    public bool LiveShowFiles { get; set; } = true;

    /// <summary>Lo que hay ahora (copia: se puede leer desde otro hilo).</summary>
    public (bool Enabled, bool ShowFiles) Live()
    {
        lock (_sync) return (LiveEnabled, LiveShowFiles);
    }

    /// <summary>Cambia lo que venga y lo guarda.</summary>
    public void SetLive(bool? enabled, bool? showFiles)
    {
        lock (_sync)
        {
            if (enabled is { } e) LiveEnabled = e;
            if (showFiles is { } f) LiveShowFiles = f;
            Save();
        }
    }
}
