namespace GameEngine.Graphics3D;

/// <summary>This machine cannot draw 3D. The message says what is missing.</summary>
public sealed class GraphicsUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
