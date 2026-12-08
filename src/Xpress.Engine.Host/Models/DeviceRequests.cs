namespace Xpress.Engine.Host.Models;

/// <summary>Usar un dispositivo como destino a mano, por su raíz.</summary>
public sealed record AddTargetRequest(string Root);

/// <summary>Cambiar el tipo de un dispositivo (null: el detectado).</summary>
public sealed record DeviceKindRequest(string Id, string? Kind);

/// <summary>Alias de un dispositivo (Pepe, Ana…); null o vacío lo quita.</summary>
public sealed record DeviceAliasRequest(string Id, string? Alias);

/// <summary>Mostrar u ocultar dispositivos.</summary>
public sealed record DeviceVisibleRequest(string[]? Ids, bool Visible);

/// <summary>Dejar o no borrar desde el explorador en esos dispositivos.</summary>
public sealed record DeviceDeleteRequest(string[]? Ids, bool Allowed);

/// <summary>Profundidad de indexado de esos dispositivos (null: la de su categoría).</summary>
public sealed record DeviceIndexRequest(string[]? Ids, string? Depth);

/// <summary>Registrar una carpeta de red (<c>\\servidor\recurso</c> o una carpeta montada).</summary>
public sealed record NetworkShareRequest(string? Path);

/// <summary>Buscar la app en otro equipo por su IP (y su puerto, si no es el de siempre).</summary>
public sealed record NetworkAddressRequest(string? Address, int? Port);

/// <summary>Emparejar con el equipo de esa IP usando el código que enseña su pantalla.</summary>
public sealed record NetworkPairRequest(string? Address, int? Port, string? Code);
