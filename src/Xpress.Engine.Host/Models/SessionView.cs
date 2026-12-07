namespace Xpress.Engine.Server.Models;

/// <summary>Resumen de una sesión sin terminar o guardada, para enseñarla.</summary>
public sealed record SessionView(string? Name, DateTime SavedAt, IReadOnlyList<SessionDeviceView> Devices, int Files, long Bytes);

public sealed record SessionDeviceView(string Root, string Name, int Files, long Bytes);
