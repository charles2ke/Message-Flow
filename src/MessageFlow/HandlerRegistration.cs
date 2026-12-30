namespace MessageFlow;

/// <summary>
/// Describes a handler of a <see cref="HandlerRegistry{TRequest, TResponse}"/>.
/// </summary>
/// <param name="Name">The unique name of the handler.</param>
/// <param name="Order">The position of the handler; lower values run first.</param>
/// <param name="HandlerType">The type to resolve, or <see langword="null"/> for a supplied instance or factory.</param>
public sealed record HandlerRegistration(string Name, int Order, Type? HandlerType);
