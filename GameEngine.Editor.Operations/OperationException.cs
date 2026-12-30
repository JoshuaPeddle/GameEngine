namespace GameEngine.Editor.Operations;

// A problem the caller can act on. The message is shown as written, so it says what was wrong
// and what is allowed; anything else that escapes an operation is a bug in this library.
public sealed class OperationException(string message) : Exception(message);
