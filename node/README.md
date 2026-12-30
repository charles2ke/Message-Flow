# MessageFlow for Node.js

The Node.js/TypeScript port of the MessageFlow **Chain of Responsibility** library. It mirrors the
Java and .NET APIs: an ordered set of handlers is composed once, at build time, into an immutable
pipeline that a request travels until a handler accepts it.

The library is dependency-free, runs in both Node.js and browsers, and targets ES2022.

## Installation

Add the package from npm:

```bash
npm install @charles2ke/messageflow
```

To build from source instead, clone the repository and run:

```bash
cd node
npm install
npm run build
```

## Quick start

```typescript
import { createChain } from '@charles2ke/messageflow';

const chain = createChain<number, string>()
  .useWhen(
    (request) => request < 0,
    (request, _token) => Promise.resolve(`negative:${request}`)
  )
  .useWhen(
    (request) => request === 0,
    (_request, _token) => Promise.resolve('zero')
  )
  .withFallback((request, _token) => Promise.resolve(`positive:${request}`))
  .build();

const response = await chain.execute(-7); // "negative:-7"
```

### Reusable handlers

```typescript
import { HandlerBase, CancellationToken } from '@charles2ke/messageflow';

class RefundHandler extends HandlerBase<Ticket, string> {
  protected canHandle(request: Ticket): boolean {
    return request.kind === TicketKind.Refund;
  }

  protected process(
    request: Ticket,
    cancellationToken: CancellationToken
  ): Promise<string> {
    return Promise.resolve(`refund:${request.id}`);
  }
}
```

Add it with `builder.use(new RefundHandler())`.

### Middleware

A handler may run code before *and* after the rest of the chain:

```typescript
builder.use(async (request, next, token) => {
  const started = performance.now();
  const response = await next(request, token);
  return `${response} (${(performance.now() - started).toFixed(3)} ms)`;
});
```

### Branches, merging and fallbacks

```typescript
builder.useBranch(
  (request) => request > 10,
  (branch) =>
    branch.useWhen(
      (request) => request > 100,
      (request, _token) => Promise.resolve('huge')
    )
);

builder.use(otherBuilder); // merge a chain fragment
builder.use(otherChain); // merge an already built chain
builder.withFallback((request, _token) => Promise.resolve('fallback'));
```

When no handler accepts a request and no fallback is configured, the returned promise rejects with
`UnhandledRequestError`.

### Cancellation

`CancellationToken` is propagated to every handler. Create one with a `CancellationTokenSource`;
`CancellationToken.none()` is used when `execute(request)` is called without a token.

```typescript
import { CancellationTokenSource } from '@charles2ke/messageflow';

const source = new CancellationTokenSource();
const responsePromise = chain.execute(request, source.token());
source.cancel();
```

### Observability

Both middlewares wrap the remainder of the chain, so register them first to observe the whole chain.

```typescript
builder.useLogging(logger, ChainLogLevel.Information, 'orders');
builder.useTracing(tracer, 'MessageFlow.Execute', 'number', 'string');
```

`ChainLogger` and `ChainTracer` are minimal interfaces, so adapters over any logging or tracing
framework are a few lines of code. The logging middleware never writes the request itself to the
log.

### Validation, metrics and resilience

Each of these middlewares covers everything registered after it, so their order matters:

```typescript
import { CircuitBreaker, createChain, RetryOptions } from '@charles2ke/messageflow';

// Create the breaker once and share it between the chains that call the same dependency
const breaker = new CircuitBreaker(5, 30_000);

const chain = createChain<Order, string>()
  .useMetrics(metrics, 'orders')
  .useValidation([
    async (order) =>
      order.amount > 0 ? [] : [{ field: 'amount', message: 'must be positive' }],
  ])
  .useRetry(new RetryOptions({ maxAttempts: 3 }))
  .useCircuitBreaker(breaker)
  .useTimeout(5_000)
  .use(acceptOrder, 'accept')
  .build();
```

All durations are in milliseconds.

- `useValidation` runs every validator and rejects with one `RequestValidationError` holding all the
  errors. Pass a callback as the second argument to return a response instead.
- `useRetry` does not retry cancellations, unhandled requests, validation errors or an open circuit.
  Handlers must be safe to run more than once.
- `useTimeout` rejects with `ChainTimeoutError` and cancels the token of the handlers. A handler that
  ignores the token keeps running in the background, and one that blocks the event loop cannot be timed
  out.

`ChainMetrics` is a minimal interface; this adapter records to OpenTelemetry:

```typescript
import type { Meter } from '@opentelemetry/api';
import type { ChainMetrics } from '@charles2ke/messageflow';

export function openTelemetryMetrics(meter: Meter): ChainMetrics {
  const requests = meter.createCounter('messageflow.requests');
  const duration = meter.createHistogram('messageflow.request.duration', { unit: 's' });
  const handled = meter.createCounter('messageflow.handled');

  return {
    recordRequest(chainName, outcome, durationMs) {
      const attributes = { 'messageflow.chain': chainName, 'messageflow.outcome': outcome };
      requests.add(1, attributes);
      duration.record(durationMs / 1000, attributes);
    },
    recordHandled(chainName, handlerName) {
      handled.add(1, { 'messageflow.chain': chainName, 'messageflow.handler': handlerName });
    },
  };
}
```

`withUnhandledSink(sink)` observes the requests no handler accepted, for example to store them in a
dead-letter queue, before the fallback runs or the chain rejects.

### Handler discovery and dependency injection

Declare the exported handlers with their chain and order. They run in ascending order, then by name, and
a duplicate name throws `DuplicateHandlerError`:

```typescript
// handlers.ts
import { defineHandler, HandlerBase } from '@charles2ke/messageflow';

export const ReviewHandler = defineHandler(
  { name: 'review', chain: 'orders', order: 1 },
  class extends HandlerBase<Order, string> {
    /* ... */
  }
);
```

```typescript
import { createChain, HandlerRegistry } from '@charles2ke/messageflow';
import * as handlers from './handlers.js';

const registry = new HandlerRegistry<Order, string>().scan(handlers, 'orders');
const chain = registry.applyTo(createChain<Order, string>()).build();
```

`scan` reads the exports of a module you imported, not the file system, so it also works in browsers and
bundles. `add(name, handler, order, when)` registers a handler explicitly.
`defineHandler` also accepts handler objects and functions. An omitted name defaults to a function's
name or an object's constructor name (`inline` for object literals); set an explicit name when that
default is not stable or useful.

`applyTo` takes a function that returns the instance of a handler class, so any container works. Build
the chain once per request to give its handlers per-request dependencies. With
[`tsyringe`](https://www.npmjs.com/package/tsyringe):

```typescript
function chainForRequest(session: Session) {
  const scope = container.createChildContainer();
  scope.registerInstance(Session, session);

  return registry
    .applyTo(createChain<Order, string>(), (type) => scope.resolve(type))
    .build();
}
```

`tsyringe` requires a decorated class, so declare the handler separately:

```typescript
@injectable()
export class ReviewHandler extends HandlerBase<Order, string> {
  constructor(private readonly session: Session) {
    super();
  }
  /* ... */
}

defineHandler({ name: 'review', chain: 'orders', order: 1 }, ReviewHandler);
```

### Notifications, chains without a response and streams

```typescript
import { NotificationPublisher, streamChain } from '@charles2ke/messageflow';

const publisher = new NotificationPublisher<OrderAccepted>(
  [reserveStock, sendConfirmation],
  'parallel'
);
await publisher.publish({ id: 42 });

// The handlers of this chain return an AsyncIterable
for await (const item of streamChain(numbers, 3)) {
  console.log(item);
}
```

`'sequential'`, the default, stops at the first failure. `'sequentialContinueOnError'` and `'parallel'`
run every handler and then reject with an `AggregateError`. For a request without a response, use
`createChain<Order, void>()`.

### Inspecting a chain

`describeChain(chain)` returns the names, order and nesting of the handlers as plain JSON data, and
`toMermaid(node)` renders it. Name the handlers with the last argument of `use`, `useWhen` and
`useBranch`.

## Public API

| Type | Kind | Description |
| --- | --- | --- |
| `Chain<T, R>` | interface | An immutable, pre-compiled chain of responsibility. |
| `createChain<T, R>()` | function | Factory function that creates a new `ChainBuilder`. |
| `ComposedChain<T, R>` | class | Default `Chain` implementation, composed once at build time. |
| `ChainBuilder<T, R>` | class | Builds an immutable chain from an ordered set of handlers. |
| `Handler<T, R>` | interface | A single link of a chain of responsibility. |
| `HandlerBase<T, R>` | class | Convenience base class for handlers that either fully handle a request or pass it on. |
| `NextHandler<T, R>` | type | Represents the next step of a chain of responsibility. |
| `CancellationToken` | class | Propagates a cancellation request through a chain. |
| `CancellationTokenSource` | class | Creates cancellation tokens and signals their cancellation. |
| `ChainLogger` | interface | Receives the log entries a chain writes while executing a request. |
| `ChainLogLevel` | enum | The severity of an entry written by a chain to a `ChainLogger`. |
| `ChainTracer` | interface | Creates the spans emitted by the tracing middleware. |
| `ChainSpan` | interface | A unit of tracing work covering the execution of the remainder of a chain. |
| `ChainDiagnostics` | class | The diagnostic primitives exposed to tracing infrastructure. |
| `ChainMetrics` | interface | Receives the measurements of the metrics middleware. |
| `ChainOutcome` | type | The outcome of a request recorded by `ChainMetrics`. |
| `Validator<T>` | type | Validates a request before it reaches the handlers. |
| `ValidationError` | interface | A problem found by a validator. |
| `RetryOptions` | class | Configures the retry middleware. |
| `CircuitBreaker` | class | Stops calling a failing dependency, shared between chains. |
| `CircuitState` | type | The state of a circuit breaker. |
| `HandlerRegistry<T, R>` | class | Collects handlers and adds them to a chain in a deterministic order. |
| `defineHandler()` | function | Declares the chain, order and name of a discovered handler. |
| `NotificationPublisher<T>` | class | Publishes a notification to every handler. |
| `NotificationHandler<T>` | type | Handles a notification. |
| `PublishStrategy` | type | How a publisher invokes its handlers. |
| `streamChain()` | function | Executes a chain that responds with a stream and yields its items. |
| `describeChain()` | function | Describes a chain as a `ChainNode`. |
| `toMermaid()` | function | Renders a `ChainNode` as a Mermaid flowchart. |
| `ChainNode` | interface | Describes a chain or one of its steps. |
| `UnhandledSink<T>` | type | Observes the requests no handler accepted. |
| `UnhandledRequestError` | class | Thrown when no handler accepted the request and no fallback was configured. |
| `RequestValidationError` | class | Thrown for an invalid request, with all of its errors. |
| `ChainTimeoutError` | class | Thrown when the chain did not complete in time. |
| `CircuitOpenError` | class | Thrown when a circuit breaker rejected the request. |
| `DuplicateHandlerError` | class | Thrown when a handler name is already registered. |

## Build and test

```bash
cd node
npm install
npm run build
npm test
```

The build treats compiler warnings and unused variables as errors. Tests use the built-in Node.js
test runner.

## Differences from the .NET and Java libraries

- Asynchrony uses native JavaScript `Promise` instead of `ValueTask` (.NET) or `CompletionStage`
  (Java).
- The factory function is `createChain()` instead of a static `Chain.create()` method, to better
  match JavaScript conventions.
- Error handling uses `UnhandledRequestError` (an `Error` subclass) instead of
  `UnhandledRequestException`.
- Cancellation errors are plain `Error` objects with `name = 'CancellationError'` instead of a
  dedicated exception class.
- The compiled output is plain ESM that runs unmodified in browsers as well as Node.js, with no
  Node.js built-in modules in the library code.
- Discovery reads the exports of an imported module, because classes cannot be scanned at run time.
- Dependency injection needs no extra package: `applyTo` accepts the lookup function of any container.
- Metrics are exposed through the `ChainMetrics` abstraction, and requests without a response use `void`.
- Tracing is exposed through the `ChainTracer` abstraction, keeping the library dependency-free and
  browser-compatible.
