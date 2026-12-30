# MessageFlow for Java

The Java port of the MessageFlow **Chain of Responsibility** library. It mirrors the .NET API: an
ordered set of handlers is composed once, at build time, into an immutable pipeline that a request
travels until a handler accepts it.

The library is dependency-free and targets Java 17.

## Installation

Add the package from Maven Central:

```xml
<dependency>
  <groupId>io.github.charles2ke</groupId>
  <artifactId>messageflow</artifactId>
  <version>1.0.0</version>
</dependency>
```

The Maven `groupId` (`io.github.charles2ke`) differs from the Java package namespace
(`io.github.messageflow`) used in the examples below; both are correct.

To build from source instead, clone the repository and install the artifact locally:

```bash
cd java
mvn install
```

## Quick start

```java
import io.github.messageflow.Chain;
import java.util.concurrent.CompletableFuture;

Chain<Integer, String> chain = Chain.<Integer, String>create()
        .useWhen(request -> request < 0, (request, token) -> CompletableFuture.completedFuture("negative:" + request))
        .useWhen(request -> request == 0, (request, token) -> CompletableFuture.completedFuture("zero"))
        .withFallback((request, token) -> CompletableFuture.completedFuture("positive:" + request))
        .build();

String response = chain.execute(-7).toCompletableFuture().join(); // "negative:-7"
```

### Reusable handlers

```java
public final class RefundHandler extends HandlerBase<Ticket, String> {

    @Override
    protected boolean canHandle(Ticket request) {
        return request.kind() == TicketKind.REFUND;
    }

    @Override
    protected CompletionStage<String> process(Ticket request, CancellationToken cancellationToken) {
        return CompletableFuture.completedFuture("refund:" + request.id());
    }
}
```

Add it with `builder.use(new RefundHandler())`.

### Middleware

A handler may run code before *and* after the rest of the chain:

```java
builder.use((request, next, token) -> {
    long started = System.nanoTime();
    return next.handle(request, token)
            .thenApply(response -> response + " (" + (System.nanoTime() - started) + " ns)");
});
```

### Branches, merging and fallbacks

```java
builder.useBranch(request -> request > 10, branch -> branch
        .useWhen(request -> request > 100, (request, token) -> CompletableFuture.completedFuture("huge")));

builder.use(otherBuilder);   // merge a chain fragment
builder.use(otherChain);     // merge an already built chain
builder.withFallback((request, token) -> CompletableFuture.completedFuture("fallback"));
```

When no handler accepts a request and no fallback is configured, the returned stage completes
exceptionally with `UnhandledRequestException`.

### Cancellation

`CancellationToken` is propagated to every handler. Create one with a `CancellationTokenSource`;
`CancellationToken.none()` is used when `execute(request)` is called without a token.

```java
CancellationTokenSource source = new CancellationTokenSource();
CompletionStage<String> response = chain.execute(request, source.token());
source.cancel();
```

### Observability

Both middlewares wrap the remainder of the chain, so register them first to observe the whole chain.

```java
builder.useLogging(logger, ChainLogLevel.INFORMATION, "orders");
builder.useTracing(tracer, Integer.class, String.class);
```

`ChainLogger` and `ChainTracer` are minimal interfaces, so adapters over SLF4J or OpenTelemetry are a
few lines of code. The logging middleware never writes the request itself to the log.

### Validation, metrics and resilience

Each of these middlewares covers everything registered after it, so their order matters:

```java
// Create the breaker once and share it between the chains that call the same dependency
CircuitBreaker breaker = new CircuitBreaker(5, Duration.ofSeconds(30));

Chain<Order, String> chain = Chain.<Order, String>create()
        .useMetrics(metrics, "orders")
        .useValidation(List.of(new OrderAmountValidator()))
        .useRetry(RetryOptions.defaults().withMaxAttempts(3))
        .useCircuitBreaker(breaker)
        .useTimeout(Duration.ofSeconds(5))
        .use("accept", new AcceptOrderHandler())
        .build();
```

- `useValidation` runs every `Validator` and fails with one `RequestValidationException` holding all the
  errors. Pass a callback as the second argument to return a response instead.
- `useRetry` does not retry cancellations, unhandled requests, validation errors or an open circuit.
  Handlers must be safe to run more than once.
- `useTimeout` fails with `ChainTimeoutException` and cancels the token of the handlers. A handler that
  ignores the token keeps running in the background, and one that blocks the calling thread cannot be
  timed out.

`ChainMetrics` is a minimal interface; this adapter records to Micrometer:

```java
public final class MicrometerChainMetrics implements ChainMetrics {

    private final MeterRegistry registry;

    public MicrometerChainMetrics(MeterRegistry registry) {
        this.registry = registry;
    }

    @Override
    public void recordRequest(String chainName, ChainOutcome outcome, Duration duration) {
        registry.timer("messageflow.request.duration",
                "messageflow.chain", chainName,
                "messageflow.outcome", outcome.name().toLowerCase(Locale.ROOT)).record(duration);
    }

    @Override
    public void recordHandled(String chainName, String handlerName) {
        registry.counter("messageflow.handled",
                "messageflow.chain", chainName, "messageflow.handler", handlerName).increment();
    }
}
```

`withUnhandledSink((request, token) -> ...)` observes the requests no handler accepted, for example to
store them in a dead-letter queue, before the fallback runs or the chain fails.

### Handler discovery and Spring

Annotate the handlers with their chain and order. They run in ascending order, then by name, and a
duplicate name throws `DuplicateHandlerException`:

```java
@Component
@Scope("prototype")
@MessageHandler(chain = "orders", order = 1)
public class ReviewHandler extends HandlerBase<Order, String> { /* constructor injection works */ }
```

Spring already scans the classpath, so register the beans it found and let it create them. No extra
package is needed:

```java
@Configuration
public class OrderChainConfiguration {

    @Bean
    HandlerRegistry<Order, String> orderHandlers(ApplicationContext context) {
        var types = Arrays.stream(context.getBeanNamesForAnnotation(MessageHandler.class))
                .<Class<?>>map(context::getType)
                .toList();
        return new HandlerRegistry<Order, String>().addTypes(types, "orders");
    }

    @Bean
    @Scope("prototype")
    Chain<Order, String> orderChain(HandlerRegistry<Order, String> orderHandlers, ApplicationContext context) {
        return orderHandlers.applyTo(Chain.create(), context::getBean).build();
    }
}
```

Every injected chain gets its own handlers. In a web application, use the `request` scope for the chain
and its handlers to share them within a request.

Without a container, `new HandlerRegistry<Order, String>().scan(classLoader, "orders")` discovers the
handlers listed in `META-INF/services/io.github.messageflow.Handler`. They need the annotation and a
public constructor without parameters. `add(name, handler, order, when)` registers one explicitly.

### Notifications, void chains and streams

```java
var publisher = new NotificationPublisher<OrderAccepted>(
        List.of(reserveStock, sendConfirmation), PublishStrategy.PARALLEL);
publisher.publish(new OrderAccepted(42));
```

`SEQUENTIAL`, the default, stops at the first failure. The other strategies run every handler and then
fail with a `PublishException`.

Use `Chain<T, Void>` for requests without a response, and a chain that responds with a
`Flow.Publisher<I>` for streams. `ChainStreams.stream(chain, request, token)` executes it and fails
the subscriber once the token is cancelled.

### Inspecting a chain

`chain.describe().toMermaid()` and `.toJson()` export the names, order and nesting of the handlers. Name
them with `use(name, handler)`, `useWhen(name, ...)` and `useBranch(name, ...)`.

## Public API

| Type | Kind | Description |
| --- | --- | --- |
| `Chain<T, R>` | interface | An immutable, pre-compiled chain of responsibility, plus the `create()` factory. |
| `ComposedChain<T, R>` | class | Default `Chain` implementation, composed once at build time. |
| `ChainBuilder<T, R>` | class | Builds an immutable chain from an ordered set of handlers. |
| `Handler<T, R>` | interface | A single link of a chain of responsibility. |
| `HandlerBase<T, R>` | class | Convenience base class for handlers that either fully handle a request or pass it on. |
| `NextHandler<T, R>` | interface | Represents the next step of a chain of responsibility. |
| `CancellationToken` | class | Propagates a cancellation request through a chain. |
| `CancellationTokenSource` | class | Creates cancellation tokens and signals their cancellation. |
| `ChainLogger` | interface | Receives the log entries a chain writes while executing a request. |
| `ChainLogLevel` | enum | The severity of an entry written by a chain to a `ChainLogger`. |
| `ChainTracer` | interface | Creates the spans emitted by the tracing middleware. |
| `ChainSpan` | interface | A unit of tracing work covering the execution of the remainder of a chain. |
| `ChainDiagnostics` | class | The diagnostic primitives exposed to tracing infrastructure. |
| `ChainMetrics` | interface | Receives the measurements of the metrics middleware. |
| `ChainOutcome` | enum | The outcome of a request recorded by `ChainMetrics`. |
| `Validator<T>` | interface | Validates a request before it reaches the handlers. |
| `ValidationError` | record | A problem found by a validator. |
| `RetryOptions` | record | Configures the retry middleware. |
| `CircuitBreaker` | class | Stops calling a failing dependency, shared between chains. |
| `CircuitState` | enum | The state of a circuit breaker. |
| `HandlerRegistry<T, R>` | class | Collects handlers and adds them to a chain in a deterministic order. |
| `HandlerRegistration` | record | Describes a registered handler. |
| `HandlerResolver` | interface | Returns the instance of a handler class, typically from a container. |
| `MessageHandler` | annotation | Declares the chain, order and name of a discovered handler. |
| `NotificationPublisher<T>` | class | Publishes a notification to every handler. |
| `NotificationHandler<T>` | interface | Handles a notification. |
| `PublishStrategy` | enum | How a publisher invokes its handlers. |
| `ChainStreams` | class | Executes chains that respond with a stream. |
| `ChainNode` | record | Describes a chain, with JSON and Mermaid exports. |
| `ChainNodeKind` | enum | The kind of a `ChainNode`. |
| `UnhandledSink<T>` | interface | Observes the requests no handler accepted. |
| `UnhandledRequestException` | class | Signals that no handler accepted the request and no fallback was configured. |
| `RequestValidationException` | class | Signals an invalid request, with all of its errors. |
| `ChainTimeoutException` | class | Signals that the chain did not complete in time. |
| `CircuitOpenException` | class | Signals that a circuit breaker rejected the request. |
| `DuplicateHandlerException` | class | Signals that a handler name is already registered. |
| `PublishException` | class | Holds the failures of the notification handlers. |

## Build and test

```bash
cd java
mvn verify
```

The build treats compiler warnings as errors and runs the JUnit 5 test suite.

## Differences from the .NET library

- Asynchrony uses `CompletionStage` instead of `ValueTask`.
- Because Java erases generics, the logging and tracing middlewares take the chain name and the
  request/response types explicitly instead of deriving them from the type arguments.
- Tracing is exposed through the `ChainTracer` abstraction rather than `System.Diagnostics.Activity`,
  keeping the library dependency-free.
- Metrics are exposed through the `ChainMetrics` abstraction rather than `System.Diagnostics.Metrics`.
- Dependency injection needs no extra package: Spring is supported by the recipe above. Discovery without
  a container relies on `ServiceLoader`, because Java has no equivalent of assembly scanning.
- Requests without a response use `Chain<T, Void>` instead of a `Unit` type.
- An unhandled request produces a failed `CompletionStage` instead of a synchronously thrown
  exception.
