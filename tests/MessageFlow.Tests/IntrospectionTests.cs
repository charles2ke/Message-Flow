namespace MessageFlow.Tests;

[Collection(DiagnosticsCollection.Name)]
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
    public async Task Validation_ParamsAcceptsIndividualValidators()
    {
        var chain = Chain.Create<string, string>()
            .UseValidation(new RejectValidator("first"), new RejectValidator("second"))
            .Build();

        var exception = await Assert.ThrowsAsync<RequestValidationException>(
            async () => await chain.ExecuteAsync("bad"));

        Assert.Equal(["first", "second"], exception.Errors.Select(error => error.Message));

        IEnumerable<IValidator<string>> validators = [new RejectValidator("enumerable")];
        var enumerableChain = Chain.Create<string, string>()
            .UseValidation(validators)
            .Build();

        var enumerableException = await Assert.ThrowsAsync<RequestValidationException>(
            async () => await enumerableChain.ExecuteAsync("bad"));
        Assert.Equal(["enumerable"], enumerableException.Errors.Select(error => error.Message));
    }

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

    [Fact]
    public async Task Metrics_MatchedBranchFallThrough_ReportsOnlyTheHandledTrunkStep()
    {
        var handled = new List<(object? Chain, object? Handler)>();
        using var listener = CreateHandledListener(handled, "branch-metrics");
        listener.Start();
        var chain = Chain.Create<int, string>()
            .UseBranch(
                "branch",
                request => request == 1,
                branch => branch
                    .UseMetrics("branch-metrics")
                    .UseWhen("branch-handler", _ => false, (_, _) => ValueTask.FromResult("branch")))
            .UseWhen("trunk-handler", _ => true, (_, _) => ValueTask.FromResult("trunk"))
            .Build();

        Assert.Equal("trunk", await chain.ExecuteAsync(1));
        Assert.Equal("trunk", await chain.ExecuteAsync(2));

        Assert.Equal([("branch-metrics", "trunk-handler")], handled);
    }

    [Fact]
    public async Task Metrics_MergedFragmentFallThrough_ReportsOnlyTheHandledTrunkStep()
    {
        var handled = new List<(object? Chain, object? Handler)>();
        using var listener = CreateHandledListener(handled, "fragment-metrics");
        listener.Start();
        var fragment = Chain.Create<int, string>()
            .UseMetrics("fragment-metrics")
            .UseBranch(
                "skipped-branch",
                _ => false,
                branch => branch.UseWhen(
                    "skipped-handler",
                    _ => true,
                    (_, _) => ValueTask.FromResult("skipped")));
        var chain = Chain.Create<int, string>()
            .Use(fragment)
            .UseWhen("trunk-handler", _ => true, (_, _) => ValueTask.FromResult("trunk"))
            .Build();

        Assert.Equal("trunk", await chain.ExecuteAsync(1));

        Assert.Equal([("fragment-metrics", "trunk-handler")], handled);
    }

    [Fact]
    public async Task Metrics_IndependentExecution_DoesNotInheritObserver()
    {
        var handled = new List<(object? Chain, object? Handler)>();
        using var listener = CreateHandledListener(handled, "outer-isolation");
        listener.Start();
        var helper = Chain.Create<int, string>()
            .UseWhen("helper", _ => true, async (_, _) =>
            {
                await Task.Yield();
                return "helper";
            })
            .Build();
        var outer = Chain.Create<int, string>()
            .UseMetrics("outer-isolation")
            .Use("outer", async (request, _, token) => await helper.ExecuteAsync(request, token))
            .Build();

        Assert.Equal("helper", await outer.ExecuteAsync(1));
        Assert.Equal([("outer-isolation", "outer")], handled);
    }

    [Fact]
    public async Task Metrics_NestedObservers_BothSeeBranchHandler()
    {
        var handled = new List<(object? Chain, object? Handler)>();
        using var outerListener = CreateHandledListener(handled, "nested-outer");
        using var innerListener = CreateHandledListener(handled, "nested-inner");
        outerListener.Start();
        innerListener.Start();
        var chain = Chain.Create<int, string>()
            .UseMetrics("nested-outer")
            .UseBranch(_ => true, branch => branch
                .UseMetrics("nested-inner")
                .UseWhen("nested-handler", _ => true, (_, _) => ValueTask.FromResult("done")))
            .Build();

        Assert.Equal("done", await chain.ExecuteAsync(1));
        Assert.Equal([("nested-outer", "nested-handler"), ("nested-inner", "nested-handler")], handled);
    }

    [Fact]
    public async Task UnobservedExecution_ReusesContinuation()
    {
        var continuations = new List<NextHandler<int, string>>();
        var chain = Chain.Create<int, string>()
            .Use((request, next, token) =>
            {
                continuations.Add(next);
                return next(request, token);
            })
            .UseWhen(_ => true, (_, _) => ValueTask.FromResult("done"))
            .Build();

        Assert.Equal("done", await chain.ExecuteAsync(1));
        Assert.Equal("done", await chain.ExecuteAsync(2));
        Assert.Same(continuations[0], continuations[1]);
    }

    private static System.Diagnostics.Metrics.MeterListener CreateHandledListener(
        List<(object? Chain, object? Handler)> handled,
        string chainName)
    {
        var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Name == ChainDiagnostics.HandledCounterName)
            {
                current.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            object? chain = null;
            object? handler = null;
            foreach (var tag in tags)
            {
                if (tag.Key == ChainDiagnostics.ChainNameTag)
                {
                    chain = tag.Value;
                }
                else if (tag.Key == ChainDiagnostics.HandlerNameTag)
                {
                    handler = tag.Value;
                }
            }

            if (Equals(chain, chainName))
            {
                handled.Add((chain, handler));
            }
        });
        return listener;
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

    private sealed class RejectValidator(string message) : IValidator<string>
    {
        public ValueTask<IReadOnlyList<ValidationError>> ValidateAsync(
            string request,
            CancellationToken cancellationToken)
            => ValueTask.FromResult<IReadOnlyList<ValidationError>>(
                [new ValidationError("request", message)]);
    }
}
