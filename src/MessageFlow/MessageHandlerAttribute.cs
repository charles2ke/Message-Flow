namespace MessageFlow;

/// <summary>
/// Controls how a handler type is registered when an assembly is scanned.
/// </summary>
/// <param name="order">The position of the handler; lower values run first.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class MessageHandlerAttribute(int order = 0) : Attribute
{
    /// <summary>Gets the position of the handler; lower values run first.</summary>
    public int Order { get; } = order;

    /// <summary>Gets or sets the unique name of the handler; defaults to the full name of the type.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets a value indicating whether scanning skips the type.</summary>
    public bool Ignore { get; set; }
}
