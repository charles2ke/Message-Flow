using System.Reflection;
using MessageFlow;
using MessageFlow.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Registers MessageFlow chains and notification publishers in an <see cref="IServiceCollection"/>.
/// </summary>
public static class MessageFlowServiceCollectionExtensions
{
    private static readonly MethodInfo AddScannedChainMethod = typeof(MessageFlowServiceCollectionExtensions)
        .GetMethod(nameof(AddScannedChain), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo AddPublisherMethod = typeof(MessageFlowServiceCollectionExtensions)
        .GetMethod(nameof(TryAddPublisher), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Registers an <see cref="IChain{TRequest, TResponse}"/> whose handlers are resolved from the
    /// container.
    /// </summary>
    /// <remarks>
    /// The chain is scoped and composed once per scope, so handlers can depend on scoped services.
    /// Calling the method again for the same types adds to the same chain.
    /// </remarks>
    /// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
    /// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
    /// <param name="services">The services to add the chain to.</param>
    /// <param name="configure">Configures the chain.</param>
    /// <param name="handlerLifetime">
    /// The lifetime of the handler types that are not registered in <paramref name="services"/> yet.
    /// </param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="DuplicateHandlerException">Two handlers have the same name.</exception>
    public static IServiceCollection AddMessageFlow<TRequest, TResponse>(
        this IServiceCollection services,
        Action<MessageFlowOptions<TRequest, TResponse>> configure,
        ServiceLifetime handlerLifetime = ServiceLifetime.Scoped)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = services
            .Select(descriptor => descriptor.IsKeyedService ? null : descriptor.ImplementationInstance)
            .OfType<MessageFlowOptions<TRequest, TResponse>>()
            .FirstOrDefault();

        if (options is null)
        {
            options = new MessageFlowOptions<TRequest, TResponse>();
            services.AddSingleton(options);
            services.TryAddScoped(provider =>
                provider.GetRequiredService<MessageFlowOptions<TRequest, TResponse>>().Build(provider));
        }

        configure(options);

        foreach (var type in options.Handlers.Registrations.Select(handler => handler.HandlerType).OfType<Type>())
        {
            services.TryAdd(new ServiceDescriptor(type, type, handlerLifetime));
        }

        return services;
    }

    /// <summary>
    /// Registers a chain for every request and response pair handled in the assembly, and a publisher for
    /// every notification handled in it.
    /// </summary>
    /// <remarks>
    /// Use <see cref="MessageHandlerAttribute"/> to order, rename or ignore a type. Add middlewares and a
    /// fallback to a discovered chain with
    /// <see cref="AddMessageFlow{TRequest, TResponse}(IServiceCollection, Action{MessageFlowOptions{TRequest, TResponse}}, ServiceLifetime)"/>.
    /// </remarks>
    /// <param name="services">The services to add the chains to.</param>
    /// <param name="assembly">The assembly to scan.</param>
    /// <param name="handlerLifetime">The lifetime of the handlers.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="DuplicateHandlerException">Two handlers have the same name.</exception>
    public static IServiceCollection AddMessageFlowFromAssembly(
        this IServiceCollection services,
        Assembly assembly,
        ServiceLifetime handlerLifetime = ServiceLifetime.Scoped)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(assembly);

        var handlers = assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
            .Select(type => (Type: type, Attribute: type.GetCustomAttribute<MessageHandlerAttribute>()))
            .Where(handler => handler.Attribute is not { Ignore: true })
            .OrderBy(handler => handler.Attribute?.Order ?? 0)
            .ThenBy(handler => handler.Attribute?.Name ?? handler.Type.FullName, StringComparer.Ordinal)
            .SelectMany(
                handler => handler.Type.GetInterfaces().Where(contract => contract.IsGenericType),
                (handler, contract) => (handler.Type, Contract: contract))
            .ToArray();

        foreach (var contract in handlers
            .Select(handler => handler.Contract)
            .Where(contract => contract.GetGenericTypeDefinition() == typeof(IHandler<,>))
            .Distinct())
        {
            Invoke(AddScannedChainMethod, contract, services, assembly, handlerLifetime);
        }

        foreach (var (type, contract) in handlers
            .Where(handler => handler.Contract.GetGenericTypeDefinition() == typeof(INotificationHandler<>)))
        {
            services.TryAddEnumerable(new ServiceDescriptor(contract, type, handlerLifetime));
            Invoke(AddPublisherMethod, contract, services);
        }

        return services;
    }

    /// <summary>
    /// Registers a handler of a notification, together with a scoped
    /// <see cref="NotificationPublisher{TNotification}"/>.
    /// </summary>
    /// <typeparam name="TNotification">The type of the notification.</typeparam>
    /// <typeparam name="THandler">The type of the handler.</typeparam>
    /// <param name="services">The services to add the handler to.</param>
    /// <param name="handlerLifetime">The lifetime of the handler.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddNotificationHandler<TNotification, THandler>(
        this IServiceCollection services,
        ServiceLifetime handlerLifetime = ServiceLifetime.Scoped)
        where THandler : class, INotificationHandler<TNotification>
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(new ServiceDescriptor(
            typeof(INotificationHandler<TNotification>),
            typeof(THandler),
            handlerLifetime));
        TryAddPublisher<TNotification>(services);
        return services;
    }

    /// <summary>
    /// Selects the strategy of the <see cref="NotificationPublisher{TNotification}"/> of a notification,
    /// which is <see cref="PublishStrategy.Sequential"/> by default.
    /// </summary>
    /// <typeparam name="TNotification">The type of the notification.</typeparam>
    /// <param name="services">The services to add the publisher to.</param>
    /// <param name="strategy">How the handlers are invoked.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    public static IServiceCollection AddNotificationPublisher<TNotification>(
        this IServiceCollection services,
        PublishStrategy strategy)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.Replace(PublisherDescriptor<TNotification>(strategy));
    }

    private static void AddScannedChain<TRequest, TResponse>(
        IServiceCollection services,
        Assembly assembly,
        ServiceLifetime handlerLifetime)
        => services.AddMessageFlow<TRequest, TResponse>(
            options => options.AddHandlersFromAssembly(assembly),
            handlerLifetime);

    private static void TryAddPublisher<TNotification>(IServiceCollection services)
        => services.TryAdd(PublisherDescriptor<TNotification>(PublishStrategy.Sequential));

    private static ServiceDescriptor PublisherDescriptor<TNotification>(PublishStrategy strategy)
        => ServiceDescriptor.Scoped(provider => new NotificationPublisher<TNotification>(
            provider.GetServices<INotificationHandler<TNotification>>(),
            strategy));

    private static void Invoke(MethodInfo method, Type contract, params object[] arguments)
        => method.MakeGenericMethod(contract.GetGenericArguments())
            .Invoke(null, BindingFlags.DoNotWrapExceptions, null, arguments, null);
}
