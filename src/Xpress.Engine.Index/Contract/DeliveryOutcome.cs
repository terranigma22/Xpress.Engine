namespace Xpress.Engine.Index;

/// <summary>Qué pasó con lo que alguien entregó de un disco.</summary>
internal enum DeliveryOutcome
{
    Taken,

    /// <summary>Ese sitio ya no está en el índice.</summary>
    NotFound,

    /// <summary>De ese sitio no se espera nada: no es un disco con tabla, no está conectado, o ya hay otra entrega en marcha.</summary>
    NotExpected,

    /// <summary>No es una tabla, o llegó cortada.</summary>
    Broken,
}
