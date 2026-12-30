namespace MessageFlow.Tests;

public class ResilienceTests
{
    private static readonly TimeSpan Break = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Timeout_FastHandler_ReturnsTheResponse()
    {
        var chain = Chain.Create<string, string>()
            .UseTimeout(TimeSpan.FromMinutes(1), TimeProvider.System)
            .WithFallback((request, _) => ValueTask.FromResult(request))
            .Build();

        Assert.Equal("a", await chain.ExecuteAsync("a"));
    }

    [Fact]
    public async Task Timeout_SynchronousFailure_IsRethrown()
    {
        var chain = Chain.Create<string, string>()
            .UseTimeout(TimeSpan.FromMinutes(1))
            .WithFallback((_, _) => throw new InvalidOperationException("boom"))
            .Build();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("a"));
    }

    [Fact]
    public async Task Timeout_HandlerIgnoringTheToken_IsAbandoned()
    {
        var release = new TaskCompletionSource<string>();
        var received = CancellationToken.None;
        var chain = Chain.Create<string, string>()
            .UseTimeout(TimeSpan.FromMilliseconds(20))
            .WithFallback((_, cancellationToken) =>
            {
                received = cancellationToken;
                return new ValueTask<string>(release.Task);
            })
            .Build();

        var exception = await Assert.ThrowsAsync<ChainTimeoutException>(async () => await chain.ExecuteAsync("a"));

        Assert.Equal(TimeSpan.FromMilliseconds(20), exception.Timeout);
        Assert.True(received.IsCancellationRequested);
        release.SetException(new InvalidOperationException("too late"));
    }

    [Fact]
    public async Task Timeout_CallerCancels_ThrowsOperationCanceled()
    {
        using var source = new CancellationTokenSource();
        var chain = Chain.Create<string, string>()
            .UseTimeout(TimeSpan.FromMinutes(1))
            .WithFallback((_, _) => new ValueTask<string>(new TaskCompletionSource<string>().Task))
            .Build();

        var execution = chain.ExecuteAsync("a", source.Token).AsTask();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
    }

    [Fact]
    public async Task Timeout_CancellationCallbackFailure_StillThrowsTimeout()
    {
        var release = new TaskCompletionSource<string>();
        var callbackInvoked = new TaskCompletionSource();
        var chain = Chain.Create<string, string>()
            .UseTimeout(TimeSpan.FromMilliseconds(20))
            .WithFallback(async (_, cancellationToken) =>
            {
                using var registration = cancellationToken.Register(() =>
                {
                    callbackInvoked.SetResult();
                    throw new InvalidOperationException("callback failed");
                });
                return await release.Task;
            })
            .Build();

        await Assert.ThrowsAsync<ChainTimeoutException>(
            async () => await chain.ExecuteAsync("a"));
        await callbackInvoked.Task.WaitAsync(TimeSpan.FromSeconds(1));
        release.SetException(new InvalidOperationException("too late"));
    }

    [Fact]
    public async Task Timeout_BlockedCancellationCallback_DoesNotBlockResponse()
    {
        using var callbackEntered = new System.Threading.ManualResetEventSlim();
        using var callbackRelease = new System.Threading.ManualResetEventSlim();
        var execution = new TaskCompletionSource<string>();
        var chain = Chain.Create<string, string>()
            .UseTimeout(TimeSpan.FromMilliseconds(20))
            .WithFallback((_, cancellationToken) =>
            {
                var registration = cancellationToken.Register(
                    static state =>
                    {
                        var gates = (Tuple<ManualResetEventSlim, ManualResetEventSlim>)state!;
                        gates.Item1.Set();
                        gates.Item2.Wait();
                    },
                    Tuple.Create(callbackEntered, callbackRelease));
                return new ValueTask<string>(WaitForExecutionAsync());

                async Task<string> WaitForExecutionAsync()
                {
                    try
                    {
                        return await execution.Task.ConfigureAwait(false);
                    }
                    finally
                    {
                        registration.Dispose();
                    }
                }
            })
            .Build();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<ChainTimeoutException>(
            async () => await chain.ExecuteAsync("a"));
        stopwatch.Stop();

        Assert.True(callbackEntered.Wait(TimeSpan.FromSeconds(1)));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1));

        callbackRelease.Set();
        execution.SetResult("too late");
    }

    [Fact]
    public async Task Retry_CustomPredicate_DecidesWhatIsRetried()
    {
        var attempts = 0;
        var chain = Chain.Create<string, string>()
            .UseRetry(new RetryOptions { BaseDelay = TimeSpan.Zero, ShouldRetry = exception => exception is TimeoutException })
            .WithFallback((_, _) => ++attempts == 1 ? throw new TimeoutException() : throw new InvalidOperationException())
            .Build();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("a"));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task Retry_CancelledToken_StopsRetrying()
    {
        using var source = new CancellationTokenSource();
        var attempts = 0;
        var chain = Chain.Create<string, string>()
            .UseRetry()
            .WithFallback((_, _) =>
            {
                attempts++;
                source.Cancel();
                throw new InvalidOperationException();
            })
            .Build();

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("a", source.Token));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Retry_CancelledWhileWaiting_ThrowsOperationCanceled()
    {
        using var source = new CancellationTokenSource();
        var chain = Chain.Create<string, string>()
            .UseRetry(new RetryOptions { BaseDelay = TimeSpan.FromMinutes(1), MaxDelay = TimeSpan.FromMinutes(1) })
            .WithFallback((_, _) => throw new InvalidOperationException())
            .Build();

        var execution = chain.ExecuteAsync("a", source.Token).AsTask();
        await source.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
    }

    [Fact]
    public void Options_OutOfRange_AreRejected()
    {
        var builder = Chain.Create<string, string>();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseTimeout(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseTimeout(TimeSpan.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseRetry(new RetryOptions { MaxAttempts = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => builder.UseRetry(new RetryOptions { BaseDelay = TimeSpan.MaxValue }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => builder.UseRetry(new RetryOptions { MaxDelay = TimeSpan.MaxValue }));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseRetry(new RetryOptions { Jitter = 1.1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.UseRetry(new RetryOptions { BackoffFactor = 0.5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetryOptions().GetDelay(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CircuitBreaker(0, Break));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CircuitBreaker(1, TimeSpan.Zero));
        Assert.Equal(0, builder.Build().Count);
    }

    [Fact]
    public async Task CircuitBreaker_ClosesAfterASuccessfulProbe()
    {
        var clock = new ManualTimeProvider();
        var breaker = new CircuitBreaker(1, Break, clock);
        var chain = BreakerChain(breaker);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        Assert.Equal(CircuitState.Open, breaker.State);

        clock.Advance(Break);
        Assert.Equal(CircuitState.HalfOpen, breaker.State);
        Assert.Equal("ok", await chain.ExecuteAsync("ok"));
        Assert.Equal(CircuitState.Closed, breaker.State);
    }

    [Fact]
    public async Task CircuitBreaker_OpensAgainAfterAFailedProbe()
    {
        var clock = new ManualTimeProvider();
        var breaker = new CircuitBreaker(2, Break, clock);
        var chain = BreakerChain(breaker);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        clock.Advance(Break);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        Assert.Equal(CircuitState.Open, breaker.State);
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await chain.ExecuteAsync("ok"));
    }

    [Fact]
    public async Task CircuitBreaker_SuccessResetsTheConsecutiveFailures()
    {
        var breaker = new CircuitBreaker(2, Break);
        var chain = BreakerChain(breaker);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        await chain.ExecuteAsync("ok");
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));

        Assert.Equal(CircuitState.Closed, breaker.State);
    }

    [Fact]
    public async Task CircuitBreaker_AllowsASingleProbeAndReleasesItOnCancellation()
    {
        var clock = new ManualTimeProvider();
        var breaker = new CircuitBreaker(1, Break, clock);
        var pending = new TaskCompletionSource<string>();
        var chain = Chain.Create<string, string>()
            .UseCircuitBreaker(breaker)
            .WithFallback((request, _) => request == "fail"
                ? throw new InvalidOperationException()
                : new ValueTask<string>(pending.Task))
            .Build();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        clock.Advance(Break);

        var probe = chain.ExecuteAsync("probe").AsTask();
        await Assert.ThrowsAsync<CircuitOpenException>(async () => await chain.ExecuteAsync("second"));
        pending.SetCanceled();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);

        Assert.Equal(CircuitState.HalfOpen, breaker.State);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        Assert.Equal(CircuitState.Open, breaker.State);
    }

    [Fact]
    public async Task CircuitBreaker_IgnoresRequestsStartedBeforeATransition()
    {
        var breaker = new CircuitBreaker(1, Break);
        var pending = new TaskCompletionSource<string>();
        var chain = Chain.Create<string, string>()
            .UseCircuitBreaker(breaker)
            .WithFallback((request, _) => request == "fail"
                ? throw new InvalidOperationException()
                : new ValueTask<string>(pending.Task))
            .Build();

        var slow = chain.ExecuteAsync("slow").AsTask();
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await chain.ExecuteAsync("fail"));
        pending.SetResult("late");

        Assert.Equal("late", await slow);
        Assert.Equal(CircuitState.Open, breaker.State);
    }

    private static IChain<string, string> BreakerChain(CircuitBreaker breaker) => Chain.Create<string, string>()
        .UseCircuitBreaker(breaker)
        .WithFallback((request, _) => request == "fail"
            ? throw new InvalidOperationException()
            : ValueTask.FromResult(request))
        .Build();
}
