namespace Xpress.Engine.Server.Models;

/// <summary>
/// Una tirada. <paramref name="Explorer"/>: soltado en el explorador (en <paramref name="Folder"/>, o
/// en la raíz si no viene): como un explorador, o con la estructura de la categoría si el ajuste lo pide.
/// </summary>
public sealed record CopyRequest(string[]? Paths, int[]? TargetIds, bool? OnlyFiles, string? Mode = null, string? Folder = null, bool? Explorer = null);

/// <summary>Clonar la lista de un destino en otros.</summary>
public sealed record CloneRequest(int FromId, int[]? ToIds);
