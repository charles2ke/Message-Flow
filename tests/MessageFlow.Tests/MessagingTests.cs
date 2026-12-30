using System.Runtime.CompilerServices;

namespace MessageFlow.Tests;

public class MessagingTests
{
    [Fact]
    public async Task Unit_ChainWithoutResponse_RunsTheHandlers()
    {
        var log = new List<string>();
        var chain = Chain.Create<string>()
            .UseWhen(request => request == "a", async (request, _) =>
            {
                await Task.Yield();
                log.Add(request);
            })
            .WithFallback(async (_, _) =>
            {
                await Task.Yield();
                log.Add("fallback");
            })
            .Build();

        Assert.Equal(Unit.Value, await chain.ExecuteAsync("a"));
        await chain.ExecuteAsync("b");

        Assert.Equal(["a", "fallback"], log);
    }

    [Fact]
    public async Task Stream_YieldsTheItemsOfTheHandler()
    {
        var chain = Chain.CreateStream<int, int>()
            .UseWhen(count => count > 0, (count, _) => ValueTask.FromResult(CountAsync(count)))
            .Build();

        var items = new List<int>();
        await foreach (var item in chain.StreamAsync(3))
        {
            items.Add(item);
        }

        Assert.Equal([0, 1, 2], items);
        await Assert.ThrowsAsync<UnhandledRequestException>(async () => await FirstAsync(chain.StreamAsync(0)));
    }

    [Fact]
    public async Task Stream_CancelledDuringTheEnumeration_Stops()
    {
        using var source = new CancellationTokenSource();
        var chain = Chain.CreateStream<int, int>()
            .WithFallback((count, _) => ValueTask.FromResult(CountAsync(count)))
            .Build();
        var received = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in chain.StreamAsync(3, source.Token))
            {
                received++;
                await source.CancelAsync();
            }
        });

        Assert.Equal(1, received);
    }

    [Theory]
    [InlineData(PublishStrategy.Parallel)]
    [InlineData(PublishStrategy.SequentialContinueOnError)]
    public async Task Publish_CancelledWhileHandling_ThrowsOperationCanceled(PublishStrategy strategy)
    {
        using var source = new CancellationTokenSource();
        var publisher = new NotificationPublisher<CancellationTokenSource>([new CancellingHandler()], strategy);

        Assert.Equal(1, publisher.Count);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await publisher.PublishAsync(source, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await publisher.PublishAsync(source, source.Token));
    }

    [Theory]
    [InlineData(PublishStrategy.Sequential)]
    [InlineData(PublishStrategy.Parallel)]
    [InlineData(PublishStrategy.SequentialContinueOnError)]
    public async Task Publish_FailureAfterCancellation_ThrowsOperationCanceled(PublishStrategy strategy)
    {
        using var source = new CancellationTokenSource();
        var publisher = new NotificationPublisher<CancellationTokenSource>([new CancelAndFailHandler()], strategy);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await publisher.PublishAsync(source, source.Token));
    }

    [Fact]
    public async Task Publish_Parallel_RunsTheHandlersConcurrently()
    {
        var handler = new RendezvousHandler();
        var publisher = new NotificationPublisher<int>([handler, handler], PublishStrategy.Parallel);

        await publisher.PublishAsync(1).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Publisher_NullHandler_Throws()
        => Assert.Throws<ArgumentNullException>(() => new NotificationPublisher<int>([null!]));

    private static async Task<int> FirstAsync(IAsyncEnumerable<int> items)
    {
        await foreach (var item in items)
        {
            return item;
        }

        return -1;
    }

    private static async IAsyncEnumerable<int> CountAsync(
        int count,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < count; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }

    private sealed class CancellingHandler : INotificationHandler<CancellationTokenSource>
    {
        public async ValueTask HandleAsync(CancellationTokenSource notification, CancellationToken cancellationToken)
        {
            await notification.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private sealed class CancelAndFailHandler : INotificationHandler<CancellationTokenSource>
    {
        public async ValueTask HandleAsync(CancellationTokenSource notification, CancellationToken cancellationToken)
        {
            await notification.CancelAsync();
            throw new InvalidOperationException();
        }
    }

    private sealed class RendezvousHandler : INotificationHandler<int>
    {
        private readonly TaskCompletionSource _bothArrived = new();
        private int _arrived;

        public async ValueTask HandleAsync(int notification, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrived) == 2)
            {
                _bothArrived.SetResult();
            }

            await _bothArrived.Task;
        }
    }
}
