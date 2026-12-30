# Message-Flow

[![Sponsor](https://img.shields.io/badge/Sponsor-charles2ke-ea4aaa?logo=githubsponsors)](https://github.com/sponsors/charles2ke)

A small, dependency-free **Chain of Responsibility** library for **C#, Java, Python and Node**.

`MessageFlow` lets you compose an ordered set of handlers into an immutable chain. A request travels
through the chain until a handler accepts it; unhandled requests either hit a configured fallback or
raise `UnhandledRequestException`. The pipeline is composed once at build time, so executing a
request is just a delegate invocation.

Every port exposes the same concepts and the same composition rules, so a pipeline designed in one
language can be transcribed into any other one. Try them out in the
[**playground**](https://charles2ke.github.io/Message-Flow/), where the API is served by the
JavaScript port running in your browser.

<!-- BEGIN AUTO-GENERATED: packages -->
[![NuGet](https://img.shields.io/nuget/v/MessageFlow)](https://www.nuget.org/packages/MessageFlow)
[![Maven Central](https://img.shields.io/badge/Maven%20Central-unreleased-lightgrey)](#releases-and-versioning)
[![PyPI](https://img.shields.io/badge/PyPI-unreleased-lightgrey)](#releases-and-versioning)
[![npm](https://img.shields.io/badge/npm-unreleased-lightgrey)](#releases-and-versioning)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE)
<!-- END AUTO-GENERATED: packages -->

<!-- BEGIN AUTO-GENERATED: coverage -->
![line coverage](https://img.shields.io/badge/line%20coverage-100%25-brightgreen)
![branch coverage](https://img.shields.io/badge/branch%20coverage-100%25-brightgreen)
<!-- END AUTO-GENERATED: coverage -->

## How it works

A request enters the chain and is offered to each handler in registration order. The first handler
that accepts it produces the response; middleware-style handlers can also run code after the rest of
the chain returns. If no handler accepts the request, the configured fallback runs — or
`UnhandledRequestException` is thrown when there is none.

```mermaid
flowchart LR
    request([Request]) --> h1

    subgraph chain ["IChain (pre-compiled pipeline)"]
        direction LR
        h1[Handler 1] -- next --> h2[Handler 2] -- next --> hn[Handler N]
    end

    hn -- next --> terminal{Fallback configured?}
    terminal -- yes --> fallback[Fallback]
    terminal -- no --> error([UnhandledRequestException])

    h1 -- handled --> response([Response])
    h2 -- handled --> response
    hn -- handled --> response
    fallback --> response
```

## Features

- Async-first API built on `ValueTask`, with full `CancellationToken` propagation.
- Immutable, pre-compiled pipelines — no per-request allocation for chain traversal.
- Three ways to add a link: an `IHandler<,>` implementation, the `HandlerBase<,>` convenience class,
  or an inline lambda.
- Middleware-style handlers can run code before *and* after the rest of the chain.
- Nested branches via `UseBranch`, with automatic fall-through back to the parent chain.
- Merging of separately authored chain fragments — or already built chains — via `Use`.
- Optional fallback for unhandled requests.
- Opt-in observability: `UseLogging` for structured log entries and `UseTracing` for
  `System.Diagnostics.Activity` traces — no third-party dependency required.
- Built-in middlewares for validation, metrics, timeouts, retries and circuit breaking.
- Handler discovery with a deterministic order and duplicate detection, plus an optional
  `Microsoft.Extensions.DependencyInjection` package with scoped handlers.
- Notifications for many handlers, chains without a response and streamed responses.
- Export of the composition as JSON or Mermaid, and a sink that observes unhandled requests.
- Behaviour shared by every port and verified by one [conformance suite](conformance/README.md).

## Installation

The C# library targets `net8.0` and `net10.0`. Install it from NuGet:

```bash
dotnet add package MessageFlow
```

The core package has no dependencies. Registration in a `Microsoft.Extensions.DependencyInjection`
container is a separate, optional package, available from the next release:

```bash
dotnet add package MessageFlow.DependencyInjection
```

To build from source instead, clone the repository and add a project reference:

```bash
dotnet add reference src/MessageFlow/MessageFlow.csproj
```

The other ports are installed with their own package manager:

| Language | Package | Install | Documentation |
| --- | --- | --- | --- |
| C# (.NET 8 or .NET 10) | `MessageFlow` | `dotnet add package MessageFlow` | this file |
| Java 17 | `io.github.charles2ke:messageflow` | Maven or Gradle dependency | [`java`](java/README.md) |
| Python 3.9+ | `messageflow` | `pip install messageflow` | [`python`](python/README.md) |
| Node 20+ | `@charles2ke/messageflow` | `npm install @charles2ke/messageflow` | [`node`](node/README.md) |

The ports mirror this API, adapted to the idioms of their language: `ValueTask` in C#,
`CompletionStage` in Java, `async`/`await` coroutines in Python and `Promise` in TypeScript. Each
port README documents the differences.

## Playground

<https://charles2ke.github.io/Message-Flow/> lists the four ports and embeds a Swagger UI for a small
API built on the library — listing the supported languages, describing the ticket triage chain,
executing it and composing an ad-hoc chain from a JSON description. The endpoints are answered inside
the page by the JavaScript port, so *Try it out* composes and runs a real chain and nothing is sent
over the network. The API description lives in [`docs/public/openapi.yaml`](docs/public/openapi.yaml)
and the site is built and deployed by [`.github/workflows/pages.yml`](.github/workflows/pages.yml);
see [`docs`](docs/README.md) to run it locally.

## Quick start

The examples below use C#; the [Java](java/README.md), [Python](python/README.md) and
[Node](node/README.md) READMEs show the same pipelines in their own syntax.

```csharp
using MessageFlow;

var chain = Chain.Create<int, string>()
    .UseWhen(request => request < 0, (request, _) => new ValueTask<string>($"negative:{request}"))
    .UseWhen(request => request == 0, (_, _) => new ValueTask<string>("zero"))
    .WithFallback((request, _) => new ValueTask<string>($"positive:{request}"))
    .Build();

string response = await chain.ExecuteAsync(-7); // "negative:-7"
```

### Reusable handlers

```csharp
public sealed class RefundHandler : HandlerBase<Ticket, string>
{
    protected override bool CanHandle(Ticket ticket) => ticket.Kind == TicketKind.Refund;

    protected override ValueTask<string> ProcessAsync(Ticket ticket, CancellationToken cancellationToken)
        => new($"refund issued for {ticket.Id}");
}

var chain = Chain.Create<Ticket, string>()
    .Use(new RefundHandler())
    .Use(new EscalationHandler())
    .Build(); // throws UnhandledRequestException when nothing handles the ticket
```

### Middleware-style handlers

An inline handler receives the next step of the chain, so it can wrap the remainder — useful for
logging, timing or result post-processing:

```csharp
var chain = Chain.Create<string, string>()
    .Use(async (request, next, cancellationToken) =>
    {
        var response = await next(request, cancellationToken);
        return response.ToUpperInvariant();
    })
    .WithFallback((request, _) => new ValueTask<string>(request))
    .Build();
```

### Branching

`UseBranch` nests a sub-chain that only runs when the predicate matches. When the predicate does not
match, the request skips the branch; when it matches but no handler of the branch accepts the
request, the request falls through to the next handler of the parent chain:

```csharp
var chain = Chain.Create<Ticket, string>()
    .UseBranch(ticket => ticket.Kind == TicketKind.Billing, branch => branch
        .Use(new RefundHandler())
        .Use(new InvoiceHandler()))
    .Use(new EscalationHandler()) // reached by billing tickets the branch did not accept
    .WithFallback((ticket, _) => new ValueTask<string>($"queued:{ticket.Id}"))
    .Build();
```

Give the branch its own fallback to stop that fall-through and terminate inside the branch instead:

```csharp
.UseBranch(ticket => ticket.Kind == TicketKind.Billing, branch => branch
    .Use(new RefundHandler())
    .WithFallback((ticket, _) => new ValueTask<string>($"billing backlog:{ticket.Id}")))
```

The branch is composed at `Build()` time alongside the rest of the pipeline, so it costs a single
extra delegate call per request. A branch counts as one handler towards `IChain.Count`, no matter
how many handlers it contains.

### Merging chains

`Use` also accepts another `ChainBuilder<,>`, so chain fragments authored independently — by
different teams, modules or DI registrations — can be glued together. The merged handlers are
composed against the continuation of the parent chain, so requests they do not accept keep flowing:

```csharp
static ChainBuilder<Ticket, string> BillingFragment() => Chain.Create<Ticket, string>()
    .Use(new RefundHandler())
    .Use(new InvoiceHandler());

var chain = Chain.Create<Ticket, string>()
    .Use(BillingFragment())
    .Use(new EscalationHandler()) // reached by tickets the fragment did not accept
    .WithFallback((ticket, _) => new ValueTask<string>($"queued:{ticket.Id}"))
    .Build();
```

An already built chain can be merged the same way:

```csharp
IChain<Ticket, string> billing = BillingFragment().Build();

var chain = Chain.Create<Ticket, string>()
    .Use(billing)
    .Use(new EscalationHandler())
    .Build();
```

Chains built by `Build()` are re-composed into the parent, so an unhandled request falls through
instead of throwing `UnhandledRequestException` — no exceptions are used for control flow. A custom
`IChain<,>` implementation cannot be re-composed, so it is executed as-is and terminates the chain.

Two rules are worth remembering:

- **Fallback precedence** — if the merged fragment configures its own `WithFallback`, that fallback
  becomes the terminal step of the merged segment and the remaining handlers of the parent chain are
  never reached. This matches `UseBranch`.
- **Count** — a merged fragment counts as one handler towards `IChain.Count`, no matter how many
  handlers it contains.

Merging a builder snapshots its handlers, so later changes to the fragment do not affect chains it
was already merged into, the same fragment can be merged into several chains, and merging a builder
into itself is safe.

### Logging and tracing

`UseLogging` and `UseTracing` are middleware-style handlers that observe everything registered after
them, so registering them first observes the whole chain.

`UseLogging` writes one entry when a request enters the chain, one when it completes — including the
elapsed time — and one at `ChainLogLevel.Error` when the chain throws, before rethrowing the
exception unchanged. Only type names and durations are logged, never the request itself, so payloads
cannot leak into log storage. The `IChainLogger` abstraction keeps the library dependency-free; an
adapter over `Microsoft.Extensions.Logging.ILogger` — or any other logging framework — is a few
lines of code:

```csharp
public sealed class ChainLoggerAdapter(ILogger logger) : IChainLogger
{
    public bool IsEnabled(ChainLogLevel level) => logger.IsEnabled(Map(level));

    public void Log(ChainLogLevel level, string message, Exception? exception)
        => logger.Log(Map(level), exception, "{Message}", message);

    private static LogLevel Map(ChainLogLevel level) => level switch
    {
        ChainLogLevel.Trace => LogLevel.Trace,
        ChainLogLevel.Debug => LogLevel.Debug,
        ChainLogLevel.Information => LogLevel.Information,
        ChainLogLevel.Warning => LogLevel.Warning,
        _ => LogLevel.Error,
    };
}
```

`UseTracing` wraps the remainder of the chain in an `Activity` emitted on
`ChainDiagnostics.ActivitySource`. The activity is only created when a listener is subscribed, so an
unobserved chain costs a single delegate call. Failures set the activity status to `Error` and record
an exception event:

```csharp
var chain = Chain.Create<Ticket, string>()
    .UseLogging(logger, ChainLogLevel.Information)
    .UseTracing()
    .Use(new RefundHandler())
    .WithFallback((ticket, _) => new ValueTask<string>($"queued:{ticket.Id}"))
    .Build();
```

Collect the traces with OpenTelemetry by subscribing to the activity source:

```csharp
tracerProviderBuilder.AddSource(ChainDiagnostics.ActivitySourceName);
```

### Validation, metrics and resilience

Each of these middlewares covers everything registered after it, so their order matters. This one is a
good default: every attempt passes the circuit breaker and has its own timeout.

```csharp
// Create the breaker once and share it between the chains that call the same dependency
var breaker = new CircuitBreaker(failureThreshold: 5, breakDuration: TimeSpan.FromSeconds(30));

var chain = Chain.Create<Order, string>()
    .UseMetrics("orders")
    .UseValidation(new OrderAmountValidator())
    .UseRetry(new RetryOptions { MaxAttempts = 3 })
    .UseCircuitBreaker(breaker)
    .UseTimeout(TimeSpan.FromSeconds(5))
    .Use(new AcceptOrderHandler())
    .Build();
```

- **`UseValidation`** runs every `IValidator<TRequest>` and throws one `RequestValidationException`
  with all the errors. Pass a callback as the second argument to return a response instead.
- **`UseRetry`** waits with an exponential backoff and jitter between attempts. It does not retry
  cancellations, unhandled requests, validation errors or an open circuit. Handlers must be safe to
  run more than once.
- **`UseCircuitBreaker`** fails fast with `CircuitOpenException` after consecutive failures, then lets
  one request probe the dependency.
- **`UseTimeout`** throws `ChainTimeoutException` and cancels the token of the handlers. A handler that
  ignores the token keeps running in the background, and one that blocks its thread cannot be timed out.
- **`UseMetrics`** records the instruments below on the meter named `ChainDiagnostics.MeterName`. The
  request itself is never recorded.

| Instrument | Kind | Tags |
| --- | --- | --- |
| `messageflow.requests` | Counter | `messageflow.chain`, `messageflow.outcome`: `completed`, `unhandled`, `cancelled` or `failed` |
| `messageflow.request.duration` | Histogram, seconds | `messageflow.chain`, `messageflow.outcome` |
| `messageflow.handled` | Counter | `messageflow.chain`, `messageflow.handler`: the handler name, or `fallback` |

```csharp
meterProviderBuilder.AddMeter(ChainDiagnostics.MeterName);
```

### Unhandled requests

`WithUnhandledSink` observes the requests no handler accepted, for example to store them in a
dead-letter queue. It runs before the fallback, or before `UnhandledRequestException` is thrown:

```csharp
builder.WithUnhandledSink((ticket, token) => deadLetters.StoreAsync(ticket, token));
```

### Handler discovery and dependency injection

`AddMessageFlowFromAssembly` registers a chain for every request and response pair handled in an
assembly. Handlers run in ascending `order`, then by name, and a duplicate name throws
`DuplicateHandlerException`:

```csharp
[MessageHandler(order: 1, Name = "review")]
public sealed class ReviewHandler(OrderJournal journal) : HandlerBase<Order, string> { /* ... */ }

services.AddMessageFlowFromAssembly(typeof(ReviewHandler).Assembly);

// Optional: add middlewares, which run before the discovered handlers, and a fallback
services.AddMessageFlow<Order, string>(options => options
    .Configure((provider, builder) => builder.UseMetrics("orders").UseCircuitBreaker(breaker)));
```

Inject `IChain<Order, string>` to use it. The chain is composed once per scope and its handlers are
scoped by default, so they can depend on per-request services. `Configure` runs once per scope: create
shared state, such as a circuit breaker, outside of it.

Without a container, `HandlerRegistry<TRequest, TResponse>` offers the same ordering. `when` restricts a
handler to matching requests:

```csharp
new HandlerRegistry<Order, string>()
    .Add("vip", new VipHandler(), order: 10, when: order => order.Amount > 500)
    .AddFromAssembly(typeof(Order).Assembly)
    .ApplyTo(builder);
```

Assembly scanning uses reflection, so it is not suited to trimmed or native AOT applications.

### Notifications

A chain gives a request to the first handler that accepts it. A `NotificationPublisher<TNotification>`
gives a notification to all of its handlers:

```csharp
var publisher = new NotificationPublisher<OrderAccepted>(
    [new ReserveStock(), new SendConfirmation()],
    PublishStrategy.Parallel);

await publisher.PublishAsync(new OrderAccepted(42));
```

`Sequential`, the default, stops at the first failure. `SequentialContinueOnError` and `Parallel` run
every handler and then throw an `AggregateException`. With the container, use
`AddNotificationHandler<OrderAccepted, ReserveStock>()` or the assembly scan.

### Requests without a response and streams

```csharp
IChain<Ticket, Unit> archive = Chain.Create<Ticket>()
    .UseWhen(ticket => ticket.IsClosed, (ticket, token) => store.ArchiveAsync(ticket, token))
    .Build();

IChain<int, IAsyncEnumerable<int>> countdown = Chain.CreateStream<int, int>()
    .WithFallback((from, _) => new(CountDownAsync(from)))
    .Build();

await foreach (var number in countdown.StreamAsync(3))
{
    Console.WriteLine(number);
}
```

Middlewares cover the creation of the stream, not its enumeration: a timeout or a retry does not apply
to the individual items.

### Inspecting a chain

`Describe` exports the names, order and nesting of the handlers. The JSON format is the same in every
port:

```csharp
Console.WriteLine(chain.Describe().ToMermaid()); // or ToJson()
```

Handlers are named after their type, and lambdas `inline`. Choose a name with `Use(name, handler)` and
the named overloads of `UseWhen` and `UseBranch`; the same names appear in the metrics.

### Coming from MediatR

[Migrating from MediatR](docs/migrating-from-mediatr.md) maps requests, pipeline behaviours,
notifications, streams and assembly scanning to their equivalents here.

## Samples

The [`samples/MessageFlow.Samples`](samples/MessageFlow.Samples/README.md) project contains runnable
examples for quick start routing, `HandlerBase<,>` handlers, merged chain fragments, middleware,
fallbacks, cancellation, logging and tracing, a custom retry handler, and an order pipeline combining
dependency injection, validation, resilience and notifications:

```bash
dotnet run --project samples/MessageFlow.Samples/MessageFlow.Samples.csproj
```

## Public API (C#)

<!-- BEGIN AUTO-GENERATED: api -->
| Type | Kind | Description |
| --- | --- | --- |
| `Chain&lt;TRequest, TResponse&gt;` | class | Default IChain&lt;TRequest, TResponse&gt; implementation. The handler pipeline is composed once, at build time, so execution is a simple delegate call. |
| `ChainBuilder&lt;TRequest, TResponse&gt;` | class | Builds an immutable IChain&lt;TRequest, TResponse&gt; from an ordered set of handlers. |
| `ChainBuilderDiagnosticsExtensions` | class | Adds logging, tracing and metrics middleware to a ChainBuilder&lt;TRequest, TResponse&gt;. |
| `ChainBuilderResilienceExtensions` | class | Adds timeout, retry and circuit breaker middleware to a ChainBuilder&lt;TRequest, TResponse&gt;. |
| `ChainBuilderValidationExtensions` | class | Adds validation middleware to a ChainBuilder&lt;TRequest, TResponse&gt;. |
| `ChainDiagnostics` | class | The diagnostic primitives the library exposes to tracing and metrics infrastructure such as OpenTelemetry. |
| `Chain` | class | Entry point for creating chains of responsibility. |
| `ChainIntrospectionExtensions` | class | Exposes the composition of a chain. |
| `ChainLogLevel` | enum | The severity of an entry written by a chain to an IChainLogger. |
| `ChainNode` | record | Describes a chain, or one of its steps, for debugging and visualisation. |
| `ChainNodeKind` | enum | The kind of a ChainNode. |
| `ChainStreamExtensions` | class | Executes chains created by Chain.CreateStream&lt;TRequest, TItem&gt;. |
| `ChainTimeoutException` | class | Thrown by the timeout middleware when the remainder of the chain takes too long. |
| `CircuitBreaker` | class | Stops sending requests to a failing dependency until it had time to recover. |
| `CircuitOpenException` | class | Thrown by the circuit breaker middleware when it rejects a request without executing it. |
| `CircuitState` | enum | The state of a CircuitBreaker. |
| `DuplicateHandlerException` | class | Thrown when two handlers are registered under the same name. |
| `HandlerBase&lt;TRequest, TResponse&gt;` | class | Convenience base class for handlers that either fully handle a request or pass it on. |
| `HandlerRegistration` | record | Describes a handler of a HandlerRegistry&lt;TRequest, TResponse&gt;. |
| `HandlerRegistry&lt;TRequest, TResponse&gt;` | class | Collects handlers contributed by independent modules and adds them to a chain in a stable order. |
| `IChain&lt;TRequest, TResponse&gt;` | interface | An immutable, pre-compiled chain of responsibility. |
| `IChainLogger` | interface | Receives the log entries a chain writes while executing a request. |
| `IHandler&lt;TRequest, TResponse&gt;` | interface | A single link of a chain of responsibility. |
| `INotificationHandler&lt;in TNotification&gt;` | interface | Reacts to a notification published to any number of handlers. |
| `IValidator&lt;in TRequest&gt;` | interface | Validates a request before the handlers of a chain see it. |
| `MessageHandlerAttribute` | class | Controls how a handler type is registered when an assembly is scanned. |
| `NextHandler&lt;TRequest, TResponse&gt;` | delegate | Represents the next step of a chain of responsibility. |
| `NotificationPublisher&lt;TNotification&gt;` | class | Publishes a notification to every registered handler. Contrary to a chain, every handler receives the message and none of them produces a response. |
| `PublishStrategy` | enum | How a NotificationPublisher&lt;TNotification&gt; invokes its handlers. |
| `RequestValidationException` | class | Thrown by the validation middleware when a request is invalid. |
| `RetryOptions` | class | Configures the retry middleware. |
| `UnhandledRequestException` | class | Thrown when no handler of a chain accepted the request and no fallback was configured. |
| `Unit` | record struct | The response of a chain whose requests produce no response. |
| `UnitChainBuilderExtensions` | class | Registers handlers that return no response on a chain created by Chain.Create&lt;TRequest&gt;. |
| `ValidationError` | record | A reason why a request is invalid. |
| `MessageFlowOptions&lt;TRequest, TResponse&gt;` | class | Configures the chain registered by AddMessageFlow. |
| `MessageFlowServiceCollectionExtensions` | class | Registers MessageFlow chains and notification publishers in an IServiceCollection. |
<!-- END AUTO-GENERATED: api -->

## Repository layout

| Path | Description |
| --- | --- |
| `src/MessageFlow` | The C# library. |
| `src/MessageFlow.DependencyInjection` | Optional `Microsoft.Extensions.DependencyInjection` integration for the C# library. |
| `conformance` | The scenarios every port must pass, see [conformance](conformance/README.md). |
| `java` | The Java port of the library, see [java](java/README.md). |
| `python` | The Python port of the library, see [python](python/README.md). |
| `node` | The Node/TypeScript port of the library, see [node](node/README.md). |
| `docs` | The GitHub Pages site and the Swagger UI playground, see [docs](docs/README.md). |
| `samples/MessageFlow.Samples` | Runnable examples, see [samples/MessageFlow.Samples](samples/MessageFlow.Samples/README.md). |
| `tests/MessageFlow.Tests` | xUnit tests, gated at 100% line, branch and method coverage. |
| `benchmarks/MessageFlow.Benchmarks` | BenchmarkDotNet performance benchmarks. |
| `scripts/update_readme.py` | Regenerates the auto-generated README sections. |

## Build, test and coverage

```bash
dotnet build MessageFlow.slnx
dotnet test tests/MessageFlow.Tests/MessageFlow.Tests.csproj \
  -p:CollectCoverage=true \
  -p:Include="[MessageFlow]*%2c[MessageFlow.DependencyInjection]*" \
  -p:CoverletOutputFormat="cobertura%2cjson" \
  -p:Threshold=100 \
  -p:ThresholdType="line%2cbranch%2cmethod"
```

The build treats warnings (including .NET analyzer diagnostics) as errors, and the test run fails if
coverage drops below 100%. Formatting follows the repository `.editorconfig` and is enforced in CI:

```bash
dotnet format MessageFlow.slnx --verify-no-changes
```

The Java port is built and tested with Maven:

```bash
cd java
mvn verify
```

The Python port is installed in editable mode and tested with pytest, gated at 100% coverage:

```bash
cd python
pip install -e ".[dev]"
ruff check src tests
pytest --cov=messageflow --cov-report=term-missing --cov-fail-under=100
```

The Node port is compiled with the TypeScript compiler and tested with the built-in test runner:

```bash
cd node
npm ci
npm test
```

Each port has its own workflow — `.github/workflows/ci.yml`, `java-ci.yml`, `python-ci.yml` and
`node-ci.yml` — and the site is built by `pages.yml`. For `push` and `pull_request` events, the
Java, Python and Node workflows only run when their own directory or `conformance` changes; each also has a `workflow_dispatch`
trigger, so manual runs remain possible regardless of which files changed. Superseded runs on the
same branch are cancelled, and pull requests check the oldest and the newest supported Python
version only; the full 3.9–3.13 matrix runs on `main`.

## Performance

```bash
dotnet run --project benchmarks/MessageFlow.Benchmarks/MessageFlow.Benchmarks.csproj -c Release -- --filter '*'
```

The benchmark compares the pre-compiled chain — plain, merged, branched and fallback-terminated —
against a classic linked-list chain of responsibility for chains of 1, 5 and 20 handlers, and reports
allocations via `MemoryDiagnoser`. Benchmarks run in CI on `main` and on demand, and their results
are uploaded as a build artifact.

## Releases and versioning

The project follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html); notable changes are
recorded in [CHANGELOG.md](CHANGELOG.md).

Pushing a `v*` tag runs `.github/workflows/release.yml`, which publishes every port with the tag
version (`v1.2.3` publishes `1.2.3`, so tags must carry the full `MAJOR.MINOR.PATCH` number):

| Port | Package | Registry | Secrets |
| --- | --- | --- | --- |
| .NET | `MessageFlow`, `MessageFlow.DependencyInjection` | NuGet | `NUGET_API_KEY` |
| Java | `io.github.charles2ke:messageflow` | Maven Central | `CENTRAL_TOKEN_USERNAME`, `CENTRAL_TOKEN_PASSWORD`, `MAVEN_GPG_PRIVATE_KEY`, `MAVEN_GPG_PASSPHRASE` |
| Python | `messageflow` | PyPI | `PYPI_API_TOKEN` |
| Node | `@charles2ke/messageflow` | npm | `NPM_TOKEN` |

Each job builds its artifact unconditionally and only skips the upload step when its credentials are
missing, so a port stays unpublished until the corresponding secret is configured and a tag is
pushed. The badges above reflect that automatically: a port that is not on its registry yet shows an
`unreleased` badge instead of a broken shields.io `not found` one, and switches to the live version
badge once the package is published. The Node package is scoped because npm refuses new names that
differ from an existing package only in punctuation, and `message-flow` is already taken.

If a manual publish is ever needed, run:

```bash
(cd java && mvn -P central deploy -Drevision=1.2.3)
(cd python && python -m build && twine upload dist/*)
(cd node && npm publish)
```

The documentation site is redeployed to GitHub Pages on every push to `main` by
`.github/workflows/pages.yml`.

## Security

Security scanning is configured across these workflows:

- **CodeQL** (`.github/workflows/codeql.yml`) with the `security-extended` query suite, over the
  C#, Java, Python and TypeScript sources, on push and pull requests targeting `main`.
- **Dependency review** (`.github/workflows/dependency-review.yml`) on pull requests only.
- **OpenSSF Scorecard** (`.github/workflows/scorecard.yml`), weekly and on push to `main`.
- **`dotnet list package --vulnerable --include-transitive`** in CI (NuGet only), which fails the
  build when a vulnerable NuGet package (direct or transitive) is detected.

Each release also attaches an SPDX SBOM to its workflow run and produces signed build provenance
attestations for the .NET, Java and Python artifacts, which you can verify with:

```bash
# .NET, Java or Python artifact
gh attestation verify <artifact> --repo charles2ke/Message-Flow
```

The npm artifact is not covered by `attest-build-provenance`; it is published with
`npm publish --provenance` instead, which you can check with `npm audit signatures`.

Report vulnerabilities privately as described in [SECURITY.md](SECURITY.md) — never in a public
issue.

## Enterprise and compliance

[ENTERPRISE.md](ENTERPRISE.md) is the evidence pack for a security, legal or procurement review:
licensing and IP, data handling (no telemetry, no network access, no persistence), operational
characteristics, the supply-chain controls listed above and how to verify them, governance and
support, and how all of it maps to SOC 2, ISO 27001, NIST SSDF, SLSA, the EU Cyber Resilience Act
and GDPR questionnaires.

## Contributing and support

[CONTRIBUTING.md](CONTRIBUTING.md) describes the build, test and review process for every port, and
[SUPPORT.md](SUPPORT.md) points at the right channel for questions. Participation is governed by the
[Code of Conduct](CODE_OF_CONDUCT.md).

## Auto-updated documentation

The coverage badges and public API table above are generated from the code and the coverage report.
The `readme` job of `.github/workflows/ci.yml` reuses the coverage artifact of the test job to
regenerate them on every push to `main` and commits the result; pull requests are checked with:

```bash
python scripts/update_readme.py --check
```

The package badges are refreshed by `.github/workflows/badges.yml`, which runs daily, after every
release workflow run and on demand:

```bash
python scripts/update_readme.py --sections packages
```

That section needs network access to the registries, so it is kept out of the default sections and
out of the pull request check: a publish — or a registry outage — can never fail an unrelated pull
request, and an unreachable registry leaves the current badges untouched.

## License

Apache-2.0. See [LICENSE](LICENSE).
