namespace Xpress.Engine.Server.Models;

/// <summary>Cuerpo de las acciones de un destino: cuánto sube la prioridad o qué ruta abrir.</summary>
public sealed record PriorityRequest(int? Delta, string? Path = null);

/// <summary>Carpeta nueva, renombrar y borrar desde el explorador.</summary>
public sealed record ExplorerRequest(string? Path, string? Name, string[]? Paths);

/// <summary>Ficheros de la lista de trabajo de un destino, por su id.</summary>
public sealed record WorkRequest(long[] Ids);
