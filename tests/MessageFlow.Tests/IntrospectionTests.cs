namespace MessageFlow.Tests;

public class IntrospectionTests
{
    [Fact]
    public void Describe_DefaultNames_ComeFromTheHandlers()
    {
        var node = Chain.Create<string, string>()
            .Use(new PassThrough())
            .Use((request, next, cancellationToken) => next(request, cancellationToken))
            .UseWhen(_ => true, (request, _) => ValueTask.FromResult(request))
            .UseBranch(_ => true, _ => { })
            .UseTracing()
            .Use(new CustomChain())
            .Build()
            .Describe();

        Assert.Equal(
            ["PassThrough", "inline", "when", "branch", "tracing", "CustomChain"],
            node.Children.Select(child => child.Name));
        Assert.Equal(ChainNodeKind.External, node.Children[^1].Kind);
        Assert.Contains("\"kind\":\"external\"", node.ToJson(), StringComparison.Ordinal);
        Assert.DoesNotContain("unhandled", node.ToMermaid(), StringComparison.Ordinal);
    }

    [Fact]
    public void Describe_CustomChain_IsExternal()
    {
        var node = new CustomChain().Describe();

        Assert.Equal("CustomChain", node.Name);
        Assert.Equal(ChainNodeKind.External, node.Kind);
        Assert.Empty(node.Children);
    }

    [Fact]
    public void Describe_NamedHandlerInstance_UsesTheName()
        => Assert.Equal(
            "auth",
            Chain.Create<string, string>().Use("auth", new PassThrough()).Build().Describe().Children[0].Name);

    [Fact]
    public async Task UnhandledSink_Failure_Propagates()
    {
        var chain = Chain.Create<string, string>()
            .WithUnhandledSink((_, _) => throw new InvalidOperationException("queue is down"))
            .WithFallback((request, _) => ValueTask.FromResult(request))
            .Build();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("a"));
    }

    [Fact]
    public async Task UnhandledSink_OfAMergedFragment_IsReplacedByTheParent()
    {
        var log = new List<string>();
        var fragment = Chain.Create<string, string>().WithUnhandledSink(Sink("fragment")).Build();
        var chain = Chain.Create<string, string>().Use(fragment).WithUnhandledSink(Sink("parent")).Build();

        await Assert.ThrowsAsync<UnhandledRequestException>(async () => await chain.ExecuteAsync("a"));

        Assert.Equal(["parent"], log);

        Func<string, CancellationToken, ValueTask> Sink(string name) => (_, _) =>
        {
            log.Add(name);
            return ValueTask.CompletedTask;
        };
    }

    [Fact]
    public void Validation_NullValidator_Throws()
        => Assert.Throws<ArgumentNullException>(
            () => Chain.Create<string, string>().UseValidation((IValidator<string>)null!));

    [Fact]
    public async Task Metrics_CancelledRequest_ReportsTheOutcome()
    {
        var outcomes = new List<object?>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Name == ChainDiagnostics.RequestDurationName)
            {
                current.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, seconds, tags, _) =>
        {
            if (Equals(tags[0].Value, "String -> Version"))
            {
                Assert.True(seconds >= 0);
                outcomes.Add(tags[1].Value);
            }
        });
        listener.Start();
        var chain = Chain.Create<string, Version>()
            .UseMetrics()
            .WithFallback((_, _) => throw new OperationCanceledException())
            .Build();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await chain.ExecuteAsync("a"));

        Assert.Equal(["cancelled"], outcomes);
    }

    private sealed class PassThrough : IHandler<string, string>
    {
        public ValueTask<string> HandleAsync(
            string request,
            NextHandler<string, string> nextHandler,
            CancellationToken cancellationToken)
            => nextHandler(request, cancellationToken);
    }

    private sealed class CustomChain : IChain<string, string>
    {
        public int Count => 1;

        public ValueTask<string> ExecuteAsync(string request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(request);
    }
}
