namespace Xpress.Engine.Desktop.Telegram;

/// <summary>Cómo está Telegram, para la interfaz local. El token nunca sale: solo si lo hay y de qué bot es.</summary>
public sealed record TelegramStatus(
    bool Available, bool Enabled, bool HasToken, string? Bot, string Chat, int Interval,
    string? Error, DateTimeOffset? LastSent);
