using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace MessageFlow.Tests;

public class RegistrationTests
{
    private static readonly Assembly Assembly = typeof(RegistrationTests).Assembly;

    [Fact]
    public void AddFromAssembly_OrdersHandlersAndSkipsIgnoredTypes()
    {
        var registry = new HandlerRegistry<Order, string>().AddFromAssembly(Assembly);

        Assert.Equal(
            [
                new HandlerRegistration("audit", -10, typeof(AuditHandler)),
                new HandlerRegistration(typeof(LargeOrderHandler).FullName!, 0, typeof(LargeOrderHandler)),
                new HandlerRegistration(typeof(SmallOrderHandler).FullName!, 0, typeof(SmallOrderHandler)),
            ],
            registry.Registrations);
    }

    [Fact]
    public void Add_DuplicateName_Throws()
    {
        var registry = new HandlerRegistry<Order, string>().Add<LargeOrderHandler>();

        var exception = Assert.Throws<DuplicateHandlerException>(() => registry.AddFromAssembly(Assembly));

        Assert.Equal(typeof(LargeOrderHandler).FullName, exception.HandlerName);
    }

    [Fact]
    public async Task ApplyTo_WithoutServices_CreatesTheHandlers()
    {
        var chain = new HandlerRegistry<Order, string>()
            .Add<LargeOrderHandler>()
            .ApplyTo(Chain.Create<Order, string>())
            .Build();

        Assert.Equal("large", await chain.ExecuteAsync(new Order(500)));
    }

    [Fact]
    public async Task AddMessageFlow_ResolvesHandlersFromTheScope()
    {
        await using var provider = new ServiceCollection()
            .AddScoped<Session>()
            .AddMessageFlow<Order, string>(options => options.AddHandler<SessionHandler>())
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var chain = first.ServiceProvider.GetRequiredService<IChain<Order, string>>();

        Assert.Same(chain, first.ServiceProvider.GetRequiredService<IChain<Order, string>>());
        Assert.Equal(
            first.ServiceProvider.GetRequiredService<Session>().Id.ToString(),
            await chain.ExecuteAsync(new Order(1)));
        Assert.Equal(
            second.ServiceProvider.GetRequiredService<Session>().Id.ToString(),
            await second.ServiceProvider.GetRequiredService<IChain<Order, string>>().ExecuteAsync(new Order(1)));
        Assert.NotEqual(
            first.ServiceProvider.GetRequiredService<Session>().Id,
            second.ServiceProvider.GetRequiredService<Session>().Id);
    }

    [Fact]
    public async Task AddMessageFlow_CalledTwice_ContributesToTheSameChain()
    {
        await using var provider = new ServiceCollection()
            .AddKeyedSingleton("unrelated", new Session())
            .AddMessageFlow<Order, string>(options => options.AddHandler<LargeOrderHandler>(order => order.Amount < 1000))
            .AddMessageFlow<Order, string>(options => options.Configure(
                (_, builder) => builder.WithFallback((_, _) => ValueTask.FromResult("fallback"))))
            .BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var chain = scope.ServiceProvider.GetRequiredService<IChain<Order, string>>();

        Assert.Equal("large", await chain.ExecuteAsync(new Order(500)));
        Assert.Equal("fallback", await chain.ExecuteAsync(new Order(5000)));
    }

    [Fact]
    public async Task AddMessageFlowFromAssembly_RegistersChainsAndNotifications()
    {
        await using var provider = new ServiceCollection()
            .AddSingleton<List<string>>()
            .AddMessageFlowFromAssembly(Assembly)
            .BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var chain = scope.ServiceProvider.GetRequiredService<IChain<Order, string>>();
        Assert.Equal("small", await chain.ExecuteAsync(new Order(1)));

        await scope.ServiceProvider.GetRequiredService<NotificationPublisher<OrderPlaced>>().PublishAsync(new OrderPlaced());
        Assert.Equal(["second", "first"], provider.GetRequiredService<List<string>>());
    }

    [Fact]
    public async Task AddNotificationPublisher_SelectsTheStrategy()
    {
        await using var provider = new ServiceCollection()
            .AddNotificationHandler<Order, FailingNotificationHandler>()
            .AddNotificationPublisher<Order>(PublishStrategy.Parallel)
            .BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<NotificationPublisher<Order>>();

        await Assert.ThrowsAsync<AggregateException>(async () => await publisher.PublishAsync(new Order(1)));
    }

    public sealed record Order(int Amount);

    public sealed record OrderPlaced;

    public sealed class Session
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    [MessageHandler(-10, Name = "audit")]
    public sealed class AuditHandler : IHandler<Order, string>
    {
        public ValueTask<string> HandleAsync(
            Order request,
            NextHandler<Order, string> nextHandler,
            CancellationToken cancellationToken)
            => nextHandler(request, cancellationToken);
    }

    public sealed class SmallOrderHandler : HandlerBase<Order, string>
    {
        protected override bool CanHandle(Order request) => request.Amount < 100;

        protected override ValueTask<string> ProcessAsync(Order request, CancellationToken cancellationToken)
            => ValueTask.FromResult("small");
    }

    public sealed class LargeOrderHandler : HandlerBase<Order, string>
    {
        protected override bool CanHandle(Order request) => request.Amount >= 100;

        protected override ValueTask<string> ProcessAsync(Order request, CancellationToken cancellationToken)
            => ValueTask.FromResult("large");
    }

    [MessageHandler(Ignore = true)]
    public sealed class SessionHandler(Session session) : IHandler<Order, string>
    {
        public ValueTask<string> HandleAsync(
            Order request,
            NextHandler<Order, string> nextHandler,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(session.Id.ToString());
    }

    public abstract class AbstractHandler : HandlerBase<Order, string>;

    public sealed class GenericHandler<T> : IHandler<Order, string>
    {
        public ValueTask<string> HandleAsync(
            Order request,
            NextHandler<Order, string> nextHandler,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(typeof(T).Name);
    }

    [MessageHandler(2)]
    public sealed class FirstNotificationHandler(List<string> log) : INotificationHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced notification, CancellationToken cancellationToken)
        {
            log.Add("first");
            return ValueTask.CompletedTask;
        }
    }

    [MessageHandler(1)]
    public sealed class SecondNotificationHandler(List<string> log) : INotificationHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced notification, CancellationToken cancellationToken)
        {
            log.Add("second");
            return ValueTask.CompletedTask;
        }
    }

    [MessageHandler(Ignore = true)]
    public sealed class FailingNotificationHandler : INotificationHandler<Order>
    {
        public ValueTask HandleAsync(Order notification, CancellationToken cancellationToken)
            => throw new InvalidOperationException("boom");
    }
}
