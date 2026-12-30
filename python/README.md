# MessageFlow for Python

The Python port of the MessageFlow **Chain of Responsibility** library. It mirrors the .NET and Java APIs: an
ordered set of handlers is composed once, at build time, into an immutable pipeline that a request
travels until a handler accepts it.

The library is dependency-free and targets Python 3.9+.

## Installation

Install the package from PyPI:

```bash
pip install messageflow
```

To build from source instead, clone the repository and install locally:

```bash
cd python
pip install .
```

## Quick start

```python
import asyncio
from messageflow import Chain

async def negative_handler(request, token):
    return f"negative:{request}"

async def zero_handler(request, token):
    return "zero"

async def positive_handler(request, token):
    return f"positive:{request}"

chain = (
    Chain.create()
    .use_when(lambda request: request < 0, negative_handler)
    .use_when(lambda request: request == 0, zero_handler)
    .with_fallback(positive_handler)
    .build()
)

response = asyncio.run(chain.execute(-7))  # "negative:-7"
```

### Reusable handlers

```python
from messageflow import HandlerBase, CancellationToken

class RefundHandler(HandlerBase[Ticket, str]):
    def can_handle(self, request: Ticket) -> bool:
        return request.kind == TicketKind.REFUND

    async def process(self, request: Ticket, cancellation_token: CancellationToken) -> str:
        return f"refund:{request.id}"
```

Add it with `builder.use(RefundHandler())`.

### Middleware

A handler may run code before *and* after the rest of the chain:

```python
import time

async def timing_middleware(request, next_handler, token):
    started = time.perf_counter()
    response = await next_handler(request, token)
    elapsed = (time.perf_counter() - started) * 1000
    return f"{response} ({elapsed:.3f} ms)"

builder = Chain.create()
builder.use(timing_middleware)
```

### Branches, merging and fallbacks

```python
async def huge_handler(request, token):
    return "huge"

async def fallback_handler(request, token):
    return "fallback"

builder = Chain.create()
builder.use_branch(
    lambda request: request > 10,
    lambda branch: branch.use_when(
        lambda request: request > 100,
        huge_handler
    )
)

builder.use(other_builder)   # merge a chain fragment
builder.use(other_chain)     # merge an already built chain
builder.with_fallback(fallback_handler)
```

When no handler accepts a request and no fallback is configured, `UnhandledRequestError` is raised.

### Cancellation

`CancellationToken` is propagated to every handler. Create one with a `CancellationTokenSource`;
`CancellationToken.none()` is used when `execute(request)` is called without a token.

```python
from messageflow import CancellationTokenSource

source = CancellationTokenSource()
response = await chain.execute(request, source.token())
source.cancel()
```

### Observability

Both middlewares wrap the remainder of the chain, so register them first to observe the whole chain.

```python
builder.use_logging(logger, ChainLogLevel.INFORMATION, "orders")
builder.use_tracing(tracer, "MessageFlow.Execute", "int", "str")
```

`ChainLogger` and `ChainTracer` are minimal interfaces, so adapters over the standard `logging` module
or OpenTelemetry are a few lines of code. The logging middleware never writes the request itself to the log.

### Validation, metrics and resilience

Each of these middlewares covers everything registered after it, so their order matters:

```python
from messageflow import Chain, CircuitBreaker, RetryOptions, ValidationError

async def validate_amount(order, token):
    return [] if order.amount > 0 else [ValidationError("amount", "must be positive")]

# Create the breaker once and share it between the chains that call the same dependency
breaker = CircuitBreaker(failure_threshold=5, break_duration=30)

chain = (
    Chain.create()
    .use_metrics(metrics, "orders")
    .use_validation([validate_amount])
    .use_retry(RetryOptions(max_attempts=3))
    .use_circuit_breaker(breaker)
    .use_timeout(5)
    .use(accept_order, name="accept")
    .build()
)
```

All durations are in seconds.

- `use_validation` runs every validator and raises one `RequestValidationError` holding all the errors.
  Pass a callback as the second argument to return a response instead.
- `use_retry` does not retry cancellations, unhandled requests, validation errors or an open circuit.
  Handlers must be safe to run more than once.
- `use_timeout` raises `ChainTimeoutError` and cancels the token of the handlers. A handler that blocks
  the event loop cannot be timed out.

`ChainMetrics` is a minimal interface; this adapter records to OpenTelemetry:

```python
from messageflow import ChainMetrics

class OpenTelemetryChainMetrics(ChainMetrics):
    def __init__(self, meter):
        self._requests = meter.create_counter("messageflow.requests")
        self._duration = meter.create_histogram("messageflow.request.duration", unit="s")
        self._handled = meter.create_counter("messageflow.handled")

    def record_request(self, chain_name, outcome, duration):
        attributes = {"messageflow.chain": chain_name, "messageflow.outcome": outcome}
        self._requests.add(1, attributes)
        self._duration.record(duration, attributes)

    def record_handled(self, chain_name, handler_name):
        self._handled.add(1, {"messageflow.chain": chain_name, "messageflow.handler": handler_name})
```

`with_unhandled_sink(sink)` observes the requests no handler accepted, for example to store them in a
dead-letter queue, before the fallback runs or the chain raises.

### Handler discovery and dependency injection

Decorate the handlers with their chain and order. They run in ascending order, then by name, and a
duplicate name raises `DuplicateHandlerError`:

```python
from messageflow import HandlerBase, HandlerRegistry, message_handler

@message_handler(chain="orders", order=1)
class ReviewHandler(HandlerBase[Order, str]):
    ...

import myapp.handlers

registry = HandlerRegistry().scan(myapp.handlers, "orders")  # imports the submodules too
chain = registry.apply_to(Chain.create()).build()
```

`scan` imports every submodule of the package, so only scan your own code. `add(name, handler, order,
when)` registers a handler explicitly.

`apply_to` takes a function that returns the instance of a handler class, so any container works. Build
the chain once per request to give its handlers per-request dependencies. With
[`injector`](https://pypi.org/project/injector/):

```python
def chain_for_request(injector, session):
    scope = injector.create_child_injector(lambda binder: binder.bind(Session, to=session))
    return registry.apply_to(
        Chain.create(),
        lambda handler_type: scope.create_object(handler_type),
    ).build()
```

`injector` requires its `@inject` decorator on the constructor of the handlers.

### Notifications, chains without a response and streams

```python
from messageflow import NotificationPublisher, PublishStrategy, stream

publisher = NotificationPublisher([reserve_stock, send_confirmation], PublishStrategy.PARALLEL)
await publisher.publish(OrderAccepted(42))

async for item in stream(chain, request):  # the handlers of this chain return an async iterable
    print(item)
```

`SEQUENTIAL`, the default, stops at the first failure. The other strategies run every handler and then
raise a `PublishError`. For a request without a response, return `None` from the handlers.

### Inspecting a chain

`chain.describe().to_mermaid()` and `.to_json()` export the names, order and nesting of the handlers.
Name them with the `name` argument of `use`, `use_when` and `use_branch`.

## Public API

| Type | Kind | Description |
| --- | --- | --- |
| `Chain[T, R]` | abstract class | An immutable, pre-compiled chain of responsibility, plus the `create()` factory. |
| `ComposedChain[T, R]` | class | Default `Chain` implementation, composed once at build time. |
| `ChainBuilder[T, R]` | class | Builds an immutable chain from an ordered set of handlers. |
| `Handler[T, R]` | abstract class | A single link of a chain of responsibility. |
| `HandlerBase[T, R]` | class | Convenience base class for handlers that either fully handle a request or pass it on. |
| `NextHandler[T, R]` | type alias | Represents the next step of a chain of responsibility. |
| `CancellationToken` | class | Propagates a cancellation request through a chain. |
| `CancellationTokenSource` | class | Creates cancellation tokens and signals their cancellation. |
| `ChainLogger` | abstract class | Receives the log entries a chain writes while executing a request. |
| `ChainLogLevel` | enum | The severity of an entry written by a chain to a `ChainLogger`. |
| `ChainTracer` | abstract class | Creates the spans emitted by the tracing middleware. |
| `ChainSpan` | abstract class | A unit of tracing work covering the execution of the remainder of a chain. |
| `ChainDiagnostics` | class | The diagnostic primitives exposed to tracing infrastructure. |
| `ChainMetrics` | abstract class | Receives the measurements of the metrics middleware. |
| `Validator` | type alias | Validates a request before it reaches the handlers. |
| `ValidationError` | class | A problem found by a validator. |
| `RetryOptions` | class | Configures the retry middleware. |
| `CircuitBreaker` | class | Stops calling a failing dependency, shared between chains. |
| `CircuitState` | enum | The state of a circuit breaker. |
| `HandlerRegistry[T, R]` | class | Collects handlers and adds them to a chain in a deterministic order. |
| `HandlerRegistration` | class | Describes a registered handler. |
| `message_handler()` | decorator | Declares the chain, order and name of a discovered handler. |
| `NotificationPublisher[T]` | class | Publishes a notification to every handler. |
| `NotificationHandler` | type alias | Handles a notification. |
| `PublishStrategy` | enum | How a publisher invokes its handlers. |
| `stream()` | function | Executes a chain that responds with a stream and yields its items. |
| `ChainNode` | class | Describes a chain, with JSON and Mermaid exports. |
| `ChainNodeKind` | enum | The kind of a `ChainNode`. |
| `UnhandledSink` | type alias | Observes the requests no handler accepted. |
| `UnhandledRequestError` | exception | Raised when no handler accepted the request and no fallback was configured. |
| `RequestValidationError` | exception | Raised for an invalid request, with all of its errors. |
| `ChainTimeoutError` | exception | Raised when the chain did not complete in time. |
| `CircuitOpenError` | exception | Raised when a circuit breaker rejected the request. |
| `DuplicateHandlerError` | exception | Raised when a handler name is already registered. |
| `PublishError` | exception | Holds the failures of the notification handlers. |

## Build and test

```bash
cd python
pip install -e ".[dev]"
pytest --cov=messageflow --cov-report=term-missing --cov-fail-under=100
```

The test suite uses pytest and aims for 100% code coverage.

## Differences from the .NET library

- Asynchrony uses `async`/`await` and awaitables instead of `ValueTask`.
- Type hints use `Generic[T, R]` instead of C# generics.
- Exceptions use `UnhandledRequestError` (subclass of `RuntimeError`) instead of `UnhandledRequestException`.
- Cancellation uses `asyncio.CancelledError` instead of `OperationCanceledException`.
- The tracing middleware is exposed through the `ChainTracer` abstraction rather than `System.Diagnostics.Activity`,
  keeping the library dependency-free.
- Metrics are exposed through the `ChainMetrics` abstraction rather than `System.Diagnostics.Metrics`.
- Dependency injection needs no extra package: `apply_to` accepts the lookup function of any container.
- Requests without a response return `None` instead of a `Unit` value.
- Method names use `snake_case` (e.g., `use_when`, `with_fallback`) instead of PascalCase.
