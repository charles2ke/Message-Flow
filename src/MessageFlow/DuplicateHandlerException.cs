namespace MessageFlow;

/// <summary>
/// Thrown when two handlers are registered under the same name.
/// </summary>
/// <param name="handlerName">The name that is already registered.</param>
public sealed class DuplicateHandlerException(string handlerName)
    : InvalidOperationException($"A handler named '{handlerName}' is already registered.")
{
    /// <summary>Gets the name that is already registered.</summary>
    public string HandlerName { get; } = handlerName;
}
