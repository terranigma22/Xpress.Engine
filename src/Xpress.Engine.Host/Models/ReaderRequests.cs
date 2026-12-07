namespace Xpress.Engine.Server.Models;

/// <summary>Un lector, por la raíz del volumen que lee.</summary>
public sealed record ReaderRequest(string Root);

/// <summary>Cambiar de lector: lo pendiente de <paramref name="Root"/> pasa a leerse de <paramref name="To"/>.</summary>
public sealed record SwitchReaderRequest(string Root, string To);

/// <summary>Cuántos ficheros lee a la vez un lector.</summary>
public sealed record ReaderParallelRequest(string Root, int Value);

/// <summary>Otra carpeta que ayuda a un lector.</summary>
public sealed record ReaderHelperRequest(string Root, string Folder);
