# Migrating from MediatR

This guide maps the concepts of [MediatR](https://github.com/jbogard/MediatR) to the C# port of
MessageFlow. The main difference is the entry point: MediatR has one mediator that finds a handler by
the type of the request, while MessageFlow has one `IChain<TRequest, TResponse>` per request and
response pair, which you inject where you need it.

## Concept map

| MediatR | MessageFlow |
| --- | --- |
| `services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(assembly))` | `services.AddMessageFlowFromAssembly(assembly)` |
| `IRequest<TResponse>` marker interface | None; any type can be a request |
| `IRequestHandler<TRequest, TResponse>` | `IHandler<TRequest, TResponse>`, or `HandlerBase<TRequest, TResponse>` |
| `IRequest` without a response | `Chain.Create<TRequest>()`, an `IChain<TRequest, Unit>` |
| `ISender.Send(request)` | `IChain<TRequest, TResponse>.ExecuteAsync(request)` |
| `IPipelineBehavior<TRequest, TResponse>` | A middleware: an `IHandler<TRequest, TResponse>` that calls `nextHandler` |
| `IRequestPreProcessor<>`, `IRequestPostProcessor<,>` | A middleware with code before or after `nextHandler` |
| `IRequestExceptionHandler<,,>` | A middleware with a `try`/`catch` around `nextHandler` |
| `INotification` marker interface | None; any type can be a notification |
| `INotificationHandler<TNotification>` | `INotificationHandler<TNotification>` |
| `IPublisher.Publish(notification)` | `NotificationPublisher<TNotification>.PublishAsync(notification)` |
| `ForeachAwaitPublisher` | `PublishStrategy.Sequential`, the default |
| `TaskWhenAllPublisher` | `PublishStrategy.Parallel` |
| `IStreamRequest<TItem>` and `CreateStream(request)` | `Chain.CreateStream<TRequest, TItem>()` and `chain.StreamAsync(request)` |

## Registration

```bash
dotnet add package MessageFlow.DependencyInjection
```

```csharp
// MediatR
services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(Program).Assembly));

// MessageFlow
services.AddMessageFlowFromAssembly(typeof(Program).Assembly);
```

Handlers are scoped by default; MediatR registers them as transient by default. Pass a
`ServiceLifetime` to change it.

## Requests

```csharp
// MediatR
public sealed record GetOrder(int Id) : IRequest<string>;

public sealed class GetOrderHandler(OrderStore store) : IRequestHandler<GetOrder, string>
{
    public Task<string> Handle(GetOrder request, CancellationToken cancellationToken)
        => store.FindAsync(request.Id, cancellationToken);
}

var order = await mediator.Send(new GetOrder(1), cancellationToken);
```

```csharp
// MessageFlow
public sealed record GetOrder(int Id);

public sealed class GetOrderHandler(OrderStore store) : IHandler<GetOrder, string>
{
    public async ValueTask<string> HandleAsync(
        GetOrder request,
        NextHandler<GetOrder, string> nextHandler,
        CancellationToken cancellationToken)
        => await store.FindAsync(request.Id, cancellationToken);
}

// chain is an injected IChain<GetOrder, string>
var order = await chain.ExecuteAsync(new GetOrder(1), cancellationToken);
```

A handler that never calls `nextHandler` handles every request, which is the MediatR behaviour.
Contrary to MediatR, several handlers may share a request type: each one can pass the request on.
Order them with `[MessageHandler(order)]`. If none accepts it and there is no fallback,
`UnhandledRequestException` is thrown.

## Pipeline behaviours

The body of a behaviour barely changes:

```csharp
// MediatR
public sealed class TransactionBehavior<TRequest, TResponse>(Database database)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(
        TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        await using var transaction = await database.BeginAsync(cancellationToken);
        var response = await next();
        await transaction.CommitAsync(cancellationToken);
        return response;
    }
}
```

```csharp
// MessageFlow
public sealed class TransactionMiddleware<TRequest, TResponse>(Database database)
    : IHandler<TRequest, TResponse>
{
    public async ValueTask<TResponse> HandleAsync(
        TRequest request, NextHandler<TRequest, TResponse> nextHandler, CancellationToken cancellationToken)
    {
        await using var transaction = await database.BeginAsync(cancellationToken);
        var response = await nextHandler(request, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return response;
    }
}
```

There is no equivalent of `AddOpenBehavior`: a middleware belongs to one chain, not to every request of
the application. Put the shared ones in an extension method and call it for each chain:

```csharp
public static ChainBuilder<TRequest, TResponse> UseDefaults<TRequest, TResponse>(
    this ChainBuilder<TRequest, TResponse> builder, IServiceProvider services)
    => builder
        .UseMetrics()
        .Use("transaction", new TransactionMiddleware<TRequest, TResponse>(
            services.GetRequiredService<Database>()));

services.AddMessageFlow<GetOrder, string>(options => options
    .Configure((provider, builder) => builder.UseDefaults(provider)));
```

`Configure` adds to the chain found by the scan and always runs before its handlers.

Common behaviours have a built-in replacement:

| Behaviour | Replacement |
| --- | --- |
| Validation, usually over FluentValidation | `UseValidation(validators)` |
| Logging | `UseLogging(logger, level)` |
| Tracing and metrics | `UseTracing()`, `UseMetrics()` |
| Retry, timeout and circuit breaker | `UseRetry(...)`, `UseTimeout(...)`, `UseCircuitBreaker(...)` |
| Transactions and caching | Write a middleware, as above |

An existing FluentValidation validator needs a small adapter:

```csharp
public sealed class FluentValidatorAdapter<T>(FluentValidation.IValidator<T> validator)
    : MessageFlow.IValidator<T>
{
    public async ValueTask<IReadOnlyList<ValidationError>> ValidateAsync(
        T request, CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(request, cancellationToken);
        return [.. result.Errors.Select(error => new ValidationError(error.PropertyName, error.ErrorMessage))];
    }
}
```

## Notifications

Handlers keep their shape; `Handle` becomes `HandleAsync` and returns a `ValueTask`. Inject
`NotificationPublisher<TNotification>` instead of `IPublisher`, and select another strategy with
`services.AddNotificationPublisher<TNotification>(PublishStrategy.Parallel)`.

- `Sequential` stops at the first failure and rethrows it.
- `SequentialContinueOnError` and `Parallel` run every handler, then throw an `AggregateException` with
  all the failures.
- Parallel handlers share the scope of the publisher, so they must not share a service that is not
  thread-safe, such as a `DbContext`.

## What does not carry over

- **Dispatch by runtime type.** There is no `Send(object)`: the request and response types are known at
  compile time.
- **Polymorphic notifications.** A notification reaches the handlers of its own type only, not those of
  its base types.
- **Open generic handlers.** Scanning ignores them.

## Suggested steps

1. Add `MessageFlow.DependencyInjection` next to MediatR; both can run side by side.
2. Convert one request at a time: the handler first, then `mediator.Send` at its call sites.
3. Move the behaviours that request relies on to its chain, in the same order.
4. Remove MediatR once no `IRequest` or `INotification` is left.
