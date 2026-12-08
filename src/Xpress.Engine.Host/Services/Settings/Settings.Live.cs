namespace Xpress.Engine.Host.Services;

// La página en vivo para los clientes (ver Live/LiveServer.cs). Apagada por defecto, y sin nombres
// de ficheros salvo que el usuario lo pida: solo el nombre del dispositivo y cómo va.
public sealed partial class Settings
{
    public bool LiveEnabled { get; set; }
    public bool LiveShowFiles { get; set; }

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
