namespace GameEngine.Editor.Operations;

// A problem the caller can act on. The message is shown as written, so it says what was wrong
// and what is allowed.
public class OperationException(string message) : Exception(message);

/// <summary>Anything else that escapes an operation, which is a bug in this library. The detail is for its log.</summary>
public sealed class UnexpectedException(string message, string detail) : OperationException(message)
{
    public string Detail => detail;
}
