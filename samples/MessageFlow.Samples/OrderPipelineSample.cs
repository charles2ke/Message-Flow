using MessageFlow;
using Microsoft.Extensions.DependencyInjection;

namespace MessageFlow.Samples;

/// <summary>
/// An order flowing through the order pipeline.
/// </summary>
/// <param name="Id">The order identifier.</param>
/// <param name="Amount">The amount of the order.</param>
public sealed record Order(int Id, decimal Amount);

/// <summary>
/// A notification published when an order was accepted.
/// </summary>
/// <param name="Id">The order identifier.</param>
public sealed record OrderAccepted(int Id);

/// <summary>
/// A scoped dependency: every scope of the container gets its own journal.
/// </summary>
public sealed class OrderJournal
{
    /// <summary>Gets the entries written within the scope.</summary>
    public List<string> Entries { get; } = [];
}

/// <summary>
/// Validates that an order has a positive amount.
/// </summary>
public sealed class OrderAmountValidator : IValidator<Order>
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ValidationError>> ValidateAsync(Order request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(request.Amount > 0 ? [] : [new ValidationError("amount", "must be positive")]);
    }
}

/// <summary>
/// Sends large orders to a manual review. The order makes it run before <see cref="AcceptHandler"/>.
/// </summary>
/// <param name="journal">The journal of the current scope.</param>
[MessageHandler(order: 1, Name = "review")]
public sealed class ReviewHandler(OrderJournal journal) : HandlerBase<Order, string>
{
    /// <inheritdoc />
    protected override bool CanHandle(Order request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return request.Amount >= 1000;
    }

    /// <inheritdoc />
    protected override ValueTask<string> ProcessAsync(Order request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        journal.Entries.Add($"review:{request.Id}");
        return new($"order {request.Id} needs a review");
    }
}

/// <summary>
/// Accepts every other order and notifies the interested parties.
/// </summary>
/// <param name="publisher">Publishes the notification.</param>
[MessageHandler(order: 2, Name = "accept")]
public sealed class AcceptHandler(NotificationPublisher<OrderAccepted> publisher) : IHandler<Order, string>
{
    /// <inheritdoc />
    public async ValueTask<string> HandleAsync(
        Order request,
        NextHandler<Order, string> nextHandler,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await publisher.PublishAsync(new OrderAccepted(request.Id), cancellationToken).ConfigureAwait(false);
        return $"order {request.Id} accepted";
    }
}

/// <summary>
/// Reserves the stock of an accepted order.
/// </summary>
/// <param name="journal">The journal of the current scope.</param>
public sealed class ReserveStock(OrderJournal journal) : INotificationHandler<OrderAccepted>
{
    /// <inheritdoc />
    public ValueTask HandleAsync(OrderAccepted notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        journal.Entries.Add($"stock:{notification.Id}");
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Confirms an accepted order to the customer.
/// </summary>
/// <param name="journal">The journal of the current scope.</param>
public sealed class SendConfirmation(OrderJournal journal) : INotificationHandler<OrderAccepted>
{
    /// <inheritdoc />
    public ValueTask HandleAsync(OrderAccepted notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);

        journal.Entries.Add($"confirmation:{notification.Id}");
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Shows handlers discovered in an assembly and resolved from a container, behind the validation, metrics
/// and resilience middlewares, together with notifications and the export of the composition.
/// </summary>
public static class OrderPipelineSample
{
    /// <summary>
    /// Registers the pipeline in a container.
    /// </summary>
    /// <returns>The container.</returns>
    public static ServiceProvider BuildServices()
    {
        // Shared by every scope: it holds the state of the dependency it protects
        var circuitBreaker = new CircuitBreaker(failureThreshold: 5, breakDuration: TimeSpan.FromSeconds(30));

        return new ServiceCollection()
            .AddScoped<OrderJournal>()
            .AddMessageFlowFromAssembly(typeof(OrderPipelineSample).Assembly)
            .AddMessageFlow<Order, string>(options => options.Configure((_, builder) => builder
                .UseMetrics("orders")
                .UseValidation(
                    [new OrderAmountValidator()],
                    (order, errors) => $"order {order.Id} rejected: {string.Join(", ", errors.Select(error => $"{error.Field} {error.Message}"))}")
                .UseRetry(new RetryOptions { MaxAttempts = 3 })
                .UseCircuitBreaker(circuitBreaker)
                .UseTimeout(TimeSpan.FromSeconds(5))))
            .BuildServiceProvider(validateScopes: true);
    }

    /// <summary>
    /// Runs the sample with every order in its own scope.
    /// </summary>
    /// <param name="output">The writer receiving the sample output.</param>
    /// <param name="cancellationToken">A token used to cancel the operation.</param>
    /// <returns>The responses followed by what the handlers did, in order.</returns>
    public static async Task<IReadOnlyList<string>> RunAsync(
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var services = BuildServices();
        await using var _ = services.ConfigureAwait(false);
        var results = new List<string>();

        foreach (var order in new[] { new Order(1, 20), new Order(2, 5000), new Order(3, 0) })
        {
            var scope = services.CreateAsyncScope();
            await using var __ = scope.ConfigureAwait(false);
            var chain = scope.ServiceProvider.GetRequiredService<IChain<Order, string>>();

            results.Add(await chain.ExecuteAsync(order, cancellationToken).ConfigureAwait(false));
            results.AddRange(scope.ServiceProvider.GetRequiredService<OrderJournal>().Entries);

            if (order.Id == 1)
            {
                await output.WriteLineAsync(chain.Describe().ToMermaid()).ConfigureAwait(false);
            }
        }

        foreach (var result in results)
        {
            await output.WriteLineAsync(result).ConfigureAwait(false);
        }

        return results;
    }
}
