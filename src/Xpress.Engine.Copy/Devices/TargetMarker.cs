namespace Xpress.Engine.Copy.Internal;

/// <summary>La marca de sesión de un destino: si está en el disco o si el disco no la admitió.</summary>
internal sealed class TargetMarker
{
    /// <summary>Candado propio para escribirla o borrarla (E/S fuera del candado del núcleo).</summary>
    public Lock Lock { get; } = new();

    /// <summary>La marca está en el disco ahora.</summary>
    public bool OnDisk { get; set; }

    /// <summary>El dispositivo no admitió la marca: se reconocerá por identidad y ficheros.</summary>
    public bool Failed { get; set; }
}
