namespace Xpress.Engine.Host.Models;

/// <summary>
/// Una tirada. <paramref name="Explorer"/>: soltado en el explorador (en <paramref name="Folder"/>, o
/// en la raíz si no viene): como un explorador, o con la estructura de la categoría si el ajuste lo pide.
/// <paramref name="Move"/>: mover en vez de copiar; <c>delete</c> borra el origen y <c>recycle</c> lo
/// manda a la papelera, cuando todos los destinos lo tienen completo.
/// </summary>
public sealed record CopyRequest(string[]? Paths, int[]? TargetIds, bool? OnlyFiles, string? Mode = null, string? Folder = null, bool? Explorer = null, string? Move = null);

/// <summary>Clonar la lista de un destino en otros.</summary>
public sealed record CloneRequest(int FromId, int[]? ToIds);
