namespace Xpress.Engine.Host.Models;

/// <summary>Un evento ya redactado para la interfaz.</summary>
public sealed record FeedItem(long Seq, DateTime At, string Level, string Text);
