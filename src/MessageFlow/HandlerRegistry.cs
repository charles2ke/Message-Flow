using System.Reflection;

namespace MessageFlow;

/// <summary>
/// Collects handlers contributed by independent modules and adds them to a chain in a stable order.
/// </summary>
/// <remarks>
/// Handlers are sorted by order and then by name, using ordinal comparison, so the composition depends
/// neither on the registration order nor on the order in which types are discovered. Names are unique.
/// </remarks>
/// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
/// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
public sealed class HandlerRegistry<TRequest, TResponse>
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Gets the registered handlers, in the order they are added to a chain.</summary>
    public IReadOnlyList<HandlerRegistration> Registrations => [.. Sorted().Select(entry => entry.Registration)];

    /// <summary>
    /// Registers a handler instance.
    /// </summary>
    /// <param name="name">The unique name of the handler.</param>
    /// <param name="handler">The handler.</param>
    /// <param name="order">The position of the handler; lower values run first.</param>
    /// <param name="when">Restricts the handler to matching requests; the others skip it.</param>
    /// <returns>The same registry instance, for chaining.</returns>
    /// <exception cref="DuplicateHandlerException">The name is already registered.</exception>
    public HandlerRegistry<TRequest, TResponse> Add(
        string name,
        IHandler<TRequest, TResponse> handler,
        int order = 0,
        Func<TRequest, bool>? when = null)
    {
        ArgumentNullException.ThrowIfNull(handler);

        return Add(name, _ => handler, order, when);
    }

    /// <summary>
    /// Registers a factory, invoked every time the handlers are added to a chain.
    /// </summary>
    /// <param name="name">The unique name of the handler.</param>
    /// <param name="factory">Creates the handler from the supplied services.</param>
    /// <param name="order">The position of the handler; lower values run first.</param>
    /// <param name="when">Restricts the handler to matching requests; the others skip it.</param>
    /// <returns>The same registry instance, for chaining.</returns>
    /// <exception cref="DuplicateHandlerException">The name is already registered.</exception>
    public HandlerRegistry<TRequest, TResponse> Add(
        string name,
        Func<IServiceProvider, IHandler<TRequest, TResponse>> factory,
        int order = 0,
        Func<TRequest, bool>? when = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(factory);

        return Add(new Entry(new HandlerRegistration(name, order, null), factory, when));
    }

    /// <summary>
    /// Registers a handler type. It is resolved from the services supplied to <see cref="ApplyTo"/>, or
    /// created with its parameterless constructor when they do not know it.
    /// </summary>
    /// <typeparam name="THandler">The type of the handler.</typeparam>
    /// <param name="when">Restricts the handler to matching requests; the others skip it.</param>
    /// <returns>The same registry instance, for chaining.</returns>
    /// <exception cref="DuplicateHandlerException">The name is already registered.</exception>
    public HandlerRegistry<TRequest, TResponse> Add<THandler>(Func<TRequest, bool>? when = null)
        where THandler : class, IHandler<TRequest, TResponse>
        => AddType(typeof(THandler), when);

    /// <summary>
    /// Registers every concrete, non-generic <see cref="IHandler{TRequest, TResponse}"/> of the
    /// assembly. Use <see cref="MessageHandlerAttribute"/> to order, rename or ignore a type.
    /// </summary>
    /// <param name="assembly">The assembly to scan.</param>
    /// <returns>The same registry instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assembly"/> is <see langword="null"/>.</exception>
    /// <exception cref="DuplicateHandlerException">A name is already registered.</exception>
    public HandlerRegistry<TRequest, TResponse> AddFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        foreach (var type in assembly.GetTypes())
        {
            if (!type.IsAbstract
                && !type.ContainsGenericParameters
                && type.IsAssignableTo(typeof(IHandler<TRequest, TResponse>))
                && type.GetCustomAttribute<MessageHandlerAttribute>() is not { Ignore: true })
            {
                AddType(type, null);
            }
        }

        return this;
    }

    /// <summary>
    /// Appends the registered handlers to <paramref name="builder"/>.
    /// </summary>
    /// <param name="builder">The builder to append the handlers to.</param>
    /// <param name="services">The services the handlers are resolved from.</param>
    /// <returns><paramref name="builder"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    public ChainBuilder<TRequest, TResponse> ApplyTo(
        ChainBuilder<TRequest, TResponse> builder,
        IServiceProvider? services = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        foreach (var (registration, factory, when) in Sorted())
        {
            var handler = factory(services ?? EmptyServiceProvider.Instance);
            _ = when is null
                ? builder.Use(registration.Name, handler)
                : builder.UseBranch(registration.Name, when, branch => branch.Use(registration.Name, handler));
        }

        return builder;
    }

    private HandlerRegistry<TRequest, TResponse> AddType(Type type, Func<TRequest, bool>? when)
    {
        var attribute = type.GetCustomAttribute<MessageHandlerAttribute>();

        return Add(new Entry(
            new HandlerRegistration(attribute?.Name ?? type.FullName!, attribute?.Order ?? 0, type),
            services => (IHandler<TRequest, TResponse>)(services.GetService(type) ?? Activator.CreateInstance(type)!),
            when));
    }

    private HandlerRegistry<TRequest, TResponse> Add(Entry entry)
        => _entries.TryAdd(entry.Registration.Name, entry)
            ? this
            : throw new DuplicateHandlerException(entry.Registration.Name);

    private IEnumerable<Entry> Sorted() => _entries.Values
        .OrderBy(entry => entry.Registration.Order)
        .ThenBy(entry => entry.Registration.Name, StringComparer.Ordinal);

    private sealed record Entry(
        HandlerRegistration Registration,
        Func<IServiceProvider, IHandler<TRequest, TResponse>> Factory,
        Func<TRequest, bool>? When);

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public static readonly EmptyServiceProvider Instance = new();

        public object? GetService(Type serviceType) => null;
    }
}
