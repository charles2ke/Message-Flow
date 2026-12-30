using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MessageFlow.Tests;

/// <summary>Runs the scenarios shared by every port of the library.</summary>
[Collection(DiagnosticsCollection.Name)]
public class ConformanceTests
{
    private static readonly JsonNode Document =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "scenarios.json")))!;

    public static TheoryData<string> Scenarios => Names("scenarios");

    public static TheoryData<string> Notifications => Names("notifications");

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Chains_FollowTheSharedScenario(string name)
    {
        var scenario = Find("scenarios", name);
        var log = new Log();
        var chain = Configure(new ChainBuilder<string, string>(), scenario["chain"]!, log).Build();

        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == ChainDiagnostics.MeterName)
            {
                current.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            var kind = instrument.Name == ChainDiagnostics.HandledCounterName ? "handled" : "request";
            log.Metrics.Add($"{tags[0].Value}:{kind}:{tags[1].Value}");
        });
        listener.Start();

        foreach (var request in scenario["requests"]!.AsArray())
        {
            log.Clear();
            string? response = null;
            Exception? failure = null;

            try
            {
                response = await chain.ExecuteAsync((string)request!["input"]!);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            Assert.Equal((string?)request!["error"], ErrorName(failure));
            Assert.Equal((string?)request["response"], response);
            AssertList(request["trace"], log.Trace);
            AssertList(request["unhandled"], log.Unhandled);
            AssertList(request["metrics"], log.Metrics);

            if (request["errors"] is { } errors)
            {
                Assert.Equal(
                    errors.AsArray().Select(error => new ValidationError((string)error!["field"]!, (string)error["message"]!)),
                    Assert.IsType<RequestValidationException>(failure).Errors);
            }
        }

        if (scenario["composition"] is { } composition)
        {
            Assert.True(JsonNode.DeepEquals(composition, JsonNode.Parse(chain.Describe().ToJson())));
        }

        if (scenario["mermaid"] is { } mermaid)
        {
            Assert.Equal((string)mermaid!, chain.Describe().ToMermaid());
        }
    }

    [Theory]
    [MemberData(nameof(Notifications))]
    public async Task Notifications_FollowTheSharedScenario(string name)
    {
        var scenario = Find("notifications", name);
        var trace = new List<string>();
        var publisher = new NotificationPublisher<string>(
            scenario["handlers"]!.AsArray().Select(handler => new RecordingNotificationHandler(
                (string)handler!["name"]!,
                (bool?)handler["fails"] ?? false,
                trace)),
            Enum.Parse<PublishStrategy>((string)scenario["strategy"]!, ignoreCase: true));

        var failure = await Record.ExceptionAsync(() => publisher.PublishAsync("message").AsTask());

        IEnumerable<string> failures = failure switch
        {
            null => [],
            AggregateException aggregate => aggregate.InnerExceptions.Select(exception => exception.Message),
            _ => [failure.Message],
        };
        AssertList(scenario["failures"], failures);
        AssertList(scenario["trace"], trace);
    }

    [Fact]
    public void RetryDelays_FollowTheSharedScenario()
    {
        foreach (var scenario in Document["retryDelays"]!.AsArray())
        {
            var options = new RetryOptions
            {
                BaseDelay = TimeSpan.FromMilliseconds((double)scenario!["baseDelay"]!),
                MaxDelay = TimeSpan.FromMilliseconds((double)scenario["maxDelay"]!),
                BackoffFactor = (double)scenario["backoffFactor"]!,
                Jitter = (double)scenario["jitter"]!,
                Random = () => (double)scenario["random"]!,
            };

            Assert.Equal(
                scenario["delays"]!.AsArray().Select(delay => (double)delay!),
                scenario["delays"]!.AsArray().Select((_, index) => options.GetDelay(index + 1).TotalMilliseconds));
        }
    }

    private static TheoryData<string> Names(string section)
        => [.. Document[section]!.AsArray().Select(scenario => (string)scenario!["name"]!)];

    private static JsonNode Find(string section, string name)
        => Document[section]!.AsArray().Single(scenario => (string)scenario!["name"]! == name)!;

    private static void AssertList(JsonNode? expected, IEnumerable<string> actual)
    {
        if (expected is not null)
        {
            Assert.Equal(expected.AsArray().Select(item => (string)item!), actual);
        }
    }

    private static string? ErrorName(Exception? exception) => exception switch
    {
        null => null,
        UnhandledRequestException => "unhandled",
        RequestValidationException => "validation",
        ChainTimeoutException => "timeout",
        CircuitOpenException => "circuitOpen",
        _ => "failure",
    };

    private static ChainBuilder<string, string> Configure(ChainBuilder<string, string> builder, JsonNode chain, Log log)
    {
        foreach (var step in chain["steps"]!.AsArray())
        {
            AddStep(builder, step!, log);
        }

        if (chain["unhandledSink"] is not null)
        {
            builder.WithUnhandledSink((request, _) =>
            {
                log.Unhandled.Add(request);
                return ValueTask.CompletedTask;
            });
        }

        return chain["fallback"] is { } fallback
            ? builder.WithFallback((_, _) => ValueTask.FromResult((string)fallback!))
            : builder;
    }

    private static void AddStep(ChainBuilder<string, string> builder, JsonNode step, Log log)
    {
        var name = (string?)step["name"] ?? "";

        switch ((string)step["type"]!)
        {
            case "handler":
                builder.Use(name, Handler(step, log));
                break;
            case "when":
                builder.UseWhen(name, Accepts(step["accepts"]!), (_, _) =>
                {
                    log.Trace.Add(name);
                    return ValueTask.FromResult((string)step["response"]!);
                });
                break;
            case "middleware":
                builder.Use(name, async (request, next, cancellationToken) =>
                {
                    log.Trace.Add(name);
                    return (string)step["prefix"]! + await next(request, cancellationToken);
                });
                break;
            case "branch":
                builder.UseBranch(name, Accepts(step["accepts"]!), branch => Configure(branch, step["chain"]!, log));
                break;
            case "merge":
                builder.Use(Configure(new ChainBuilder<string, string>(), step["chain"]!, log).Build());
                break;
            case "flaky":
                var failures = (int)step["failures"]!;
                builder.Use(name, (_, _, _) =>
                {
                    log.Trace.Add(name);
                    return failures-- > 0
                        ? throw new InvalidOperationException(name)
                        : ValueTask.FromResult((string)step["response"]!);
                });
                break;
            case "hang":
                builder.Use(name, async (_, _, cancellationToken) =>
                {
                    log.Trace.Add(name);
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return "";
                });
                break;
            case "validation":
                var validators = step["rules"]!.AsArray().Select(rule => new Rule(rule!));
                _ = step["onInvalid"] is { } onInvalid
                    ? builder.UseValidation(validators, (_, _) => (string)onInvalid!)
                    : builder.UseValidation(validators);
                break;
            case "retry":
                builder.UseRetry(new RetryOptions { MaxAttempts = (int)step["maxAttempts"]!, BaseDelay = TimeSpan.Zero });
                break;
            case "timeout":
                builder.UseTimeout(TimeSpan.FromMilliseconds((int)step["milliseconds"]!));
                break;
            case "circuitBreaker":
                builder.UseCircuitBreaker(new CircuitBreaker((int)step["failureThreshold"]!, TimeSpan.FromHours(1)));
                break;
            case "metrics":
                builder.UseMetrics(name);
                break;
            case "registry":
                var registry = new HandlerRegistry<string, string>();
                foreach (var handler in step["handlers"]!.AsArray())
                {
                    registry.Add(
                        (string)handler!["name"]!,
                        new DelegateHandler(Handler(handler, log)),
                        (int)handler["order"]!,
                        handler["when"] is { } when ? Accepts(when) : null);
                }

                registry.ApplyTo(builder);
                break;
            default:
                throw new JsonException($"Unknown step '{step["type"]}'.");
        }
    }

    private static Func<string, bool> Accepts(JsonNode prefix)
        => request => request.StartsWith((string)prefix!, StringComparison.Ordinal);

    private static Func<string, NextHandler<string, string>, CancellationToken, ValueTask<string>> Handler(
        JsonNode step,
        Log log)
        => (request, next, cancellationToken) =>
        {
            log.Trace.Add((string)step["name"]!);
            return Accepts(step["accepts"]!)(request)
                ? ValueTask.FromResult((string)step["response"]!)
                : next(request, cancellationToken);
        };

    private sealed class Log
    {
        public List<string> Trace { get; } = [];

        public List<string> Unhandled { get; } = [];

        public List<string> Metrics { get; } = [];

        public void Clear()
        {
            Trace.Clear();
            Unhandled.Clear();
            Metrics.Clear();
        }
    }

    private sealed class Rule(JsonNode rule) : IValidator<string>
    {
        public ValueTask<IReadOnlyList<ValidationError>> ValidateAsync(string request, CancellationToken cancellationToken)
            => ValueTask.FromResult<IReadOnlyList<ValidationError>>(
                request.Contains((string)rule["forbids"]!, StringComparison.Ordinal)
                    ? [new ValidationError((string)rule["field"]!, (string)rule["message"]!)]
                    : []);
    }

    private sealed class DelegateHandler(
        Func<string, NextHandler<string, string>, CancellationToken, ValueTask<string>> handler)
        : IHandler<string, string>
    {
        public ValueTask<string> HandleAsync(
            string request,
            NextHandler<string, string> nextHandler,
            CancellationToken cancellationToken)
            => handler(request, nextHandler, cancellationToken);
    }

    private sealed class RecordingNotificationHandler(string name, bool fails, List<string> trace)
        : INotificationHandler<string>
    {
        public ValueTask HandleAsync(string notification, CancellationToken cancellationToken)
        {
            trace.Add(name);
            return fails ? throw new InvalidOperationException(name) : ValueTask.CompletedTask;
        }
    }
}
