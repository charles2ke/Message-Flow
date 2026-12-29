using System.Reflection;

namespace MessageFlow.DependencyInjection;

/// <summary>
/// Configures the chain registered by <c>AddMessageFlow</c>.
/// </summary>
/// <remarks>
/// Every <c>AddMessageFlow</c> call for the same request and response types contributes to the same
/// options, so independent modules can each add their handlers.
/// </remarks>
/// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
/// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
public sealed class MessageFlowOptions<TRequest, TResponse>
{
    private readonly List<Action<IServiceProvider, ChainBuilder<TRequest, TResponse>>> _configurations = [];

    internal MessageFlowOptions()
    {
    }

    /// <summary>Gets the handlers of the chain.</summary>
    public HandlerRegistry<TRequest, TResponse> Handlers { get; } = new();

    /// <summary>
    /// Registers a handler type, resolved from the container.
    /// </summary>
    /// <typeparam name="THandler">The type of the handler.</typeparam>
    /// <param name="when">Restricts the handler to matching requests; the others skip it.</param>
    /// <returns>The same options instance, for chaining.</returns>
    public MessageFlowOptions<TRequest, TResponse> AddHandler<THandler>(Func<TRequest, bool>? when = null)
        where THandler : class, IHandler<TRequest, TResponse>
    {
        Handlers.Add<THandler>(when);
        return this;
    }

    /// <summary>
    /// Registers every handler of the chain found in the assembly.
    /// </summary>
    /// <param name="assembly">The assembly to scan.</param>
    /// <returns>The same options instance, for chaining.</returns>
    public MessageFlowOptions<TRequest, TResponse> AddHandlersFromAssembly(Assembly assembly)
    {
        Handlers.AddFromAssembly(assembly);
        return this;
    }

    /// <summary>
    /// Configures the builder before the handlers are added, which is the place to register middlewares
    /// and the fallback.
    /// </summary>
    /// <remarks>
    /// The callback runs once per scope, so shared state — a <see cref="CircuitBreaker"/>, for example —
    /// must be created outside of it or resolved as a singleton.
    /// </remarks>
    /// <param name="configure">Configures the builder with the services of the current scope.</param>
    /// <returns>The same options instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is <see langword="null"/>.</exception>
    public MessageFlowOptions<TRequest, TResponse> Configure(
        Action<IServiceProvider, ChainBuilder<TRequest, TResponse>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        _configurations.Add(configure);
        return this;
    }

    internal IChain<TRequest, TResponse> Build(IServiceProvider services)
    {
        var builder = Chain.Create<TRequest, TResponse>();
        foreach (var configure in _configurations)
        {
            configure(services, builder);
        }

        return Handlers.ApplyTo(builder, services).Build();
    }
}
