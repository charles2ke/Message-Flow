namespace MessageFlow;

/// <summary>
/// Builds an immutable <see cref="IChain{TRequest, TResponse}"/> from an ordered set of handlers.
/// </summary>
/// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
/// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
public sealed class ChainBuilder<TRequest, TResponse>
{
    private readonly List<Step> _steps = [];
    private NextHandler<TRequest, TResponse>? _fallback;
    private Func<TRequest, CancellationToken, ValueTask>? _unhandledSink;
    private static readonly AsyncLocal<Action<string>?> _activeHandledObserver = new();

    internal static void NotifyActiveHandledObserver(string handlerName)
        => _activeHandledObserver.Value?.Invoke(handlerName);

    internal static Action<string>? CaptureActiveHandledObserver(Action<string>? observer)
    {
        var previous = _activeHandledObserver.Value;
        _activeHandledObserver.Value = observer is null ? previous : CombineObservers(previous, observer);
        return previous;
    }

    internal static void RestoreActiveHandledObserver(Action<string>? previous)
        => _activeHandledObserver.Value = previous;

    private static Action<string>? CombineObservers(Action<string>? first, Action<string>? second)
    {
        if (first is null) return second;
        if (second is null) return first;
        return name => { first(name); second(name); };
    }

    /// <summary>
    /// Appends a handler to the end of the chain.
    /// </summary>
    /// <param name="handler">The handler to append.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public ChainBuilder<TRequest, TResponse> Use(IHandler<TRequest, TResponse> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        return AddHandler(handler.GetType().Name, ChainNodeKind.Handler, handler);
    }

    /// <summary>
    /// Appends a named handler to the end of the chain. The name identifies the handler in
    /// <see cref="ChainIntrospectionExtensions.Describe{TRequest, TResponse}"/> and in the metrics.
    /// </summary>
    /// <param name="name">The name of the handler.</param>
    /// <param name="handler">The handler to append.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    public ChainBuilder<TRequest, TResponse> Use(string name, IHandler<TRequest, TResponse> handler)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(handler);

        return AddHandler(name, ChainNodeKind.Handler, handler);
    }

    /// <summary>
    /// Appends an inline handler to the end of the chain.
    /// </summary>
    /// <param name="handler">
    /// The handler implementation. It receives the request, the next step of the chain and a cancellation token.
    /// </param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public ChainBuilder<TRequest, TResponse> Use(
        Func<TRequest, NextHandler<TRequest, TResponse>, CancellationToken, ValueTask<TResponse>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        return AddHandler("inline", ChainNodeKind.Handler, new DelegateHandler(handler));
    }

    /// <summary>
    /// Appends a named inline handler to the end of the chain.
    /// </summary>
    /// <param name="name">The name of the handler.</param>
    /// <param name="handler">The handler implementation.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    public ChainBuilder<TRequest, TResponse> Use(
        string name,
        Func<TRequest, NextHandler<TRequest, TResponse>, CancellationToken, ValueTask<TResponse>> handler)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(handler);

        return AddHandler(name, ChainNodeKind.Handler, new DelegateHandler(handler));
    }

    /// <summary>
    /// Appends every handler of <paramref name="other"/> to the end of the chain.
    /// </summary>
    /// <remarks>
    /// The merged handlers are composed against the continuation of this chain, so a request the
    /// merged handlers do not accept flows to the next handler of this chain — unless
    /// <paramref name="other"/> configures its own fallback, which then becomes the terminal step of
    /// the merged segment and the remaining handlers of this chain are never reached.
    /// The handlers of <paramref name="other"/> are snapshotted at merge time, so later changes to
    /// <paramref name="other"/> do not affect this chain, and merging a builder into itself is safe.
    /// The merged segment counts as one handler towards
    /// <see cref="IChain{TRequest, TResponse}.Count"/>, regardless of how many handlers it contains.
    /// </remarks>
    /// <param name="other">The builder whose handlers are appended.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    public ChainBuilder<TRequest, TResponse> Use(ChainBuilder<TRequest, TResponse> other)
    {
        ArgumentNullException.ThrowIfNull(other);

        _steps.Add(new Step(other.Describe(), other.CreateComposer()));
        return this;
    }

    /// <summary>
    /// Appends an already built chain to the end of this chain.
    /// </summary>
    /// <remarks>
    /// Chains built by <see cref="Build"/> are re-composed against the continuation of this chain,
    /// so a request the merged chain does not accept flows to the next handler of this chain instead
    /// of throwing <see cref="UnhandledRequestException"/> — unless the merged chain was built with a
    /// fallback, which then becomes the terminal step of the merged segment. A custom
    /// <see cref="IChain{TRequest, TResponse}"/> implementation cannot be re-composed, so it is
    /// executed as-is and terminates the chain.
    /// The merged chain counts as one handler towards
    /// <see cref="IChain{TRequest, TResponse}.Count"/>, regardless of how many handlers it contains.
    /// </remarks>
    /// <param name="chain">The chain to append.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chain"/> is <see langword="null"/>.</exception>
    public ChainBuilder<TRequest, TResponse> Use(IChain<TRequest, TResponse> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);

        if (chain is Chain<TRequest, TResponse> composed)
        {
            _steps.Add(new Step(composed.Description, composed.Composer));
            return this;
        }

        return AddHandler(
            chain.GetType().Name,
            ChainNodeKind.External,
            new DelegateHandler((request, _, cancellationToken) => chain.ExecuteAsync(request, cancellationToken)));
    }

    /// <summary>
    /// Appends a handler that only runs when <paramref name="predicate"/> matches the request;
    /// otherwise the request flows to the next handler.
    /// </summary>
    /// <param name="predicate">Decides whether the handler is responsible for the request.</param>
    /// <param name="handler">Produces the response for accepted requests.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="predicate"/> or <paramref name="handler"/> is <see langword="null"/>.
    /// </exception>
    public ChainBuilder<TRequest, TResponse> UseWhen(
        Func<TRequest, bool> predicate,
        Func<TRequest, CancellationToken, ValueTask<TResponse>> handler)
        => UseWhen("when", predicate, handler);

    /// <summary>
    /// Appends a named handler that only runs when <paramref name="predicate"/> matches the request.
    /// </summary>
    /// <param name="name">The name of the handler.</param>
    /// <param name="predicate">Decides whether the handler is responsible for the request.</param>
    /// <param name="handler">Produces the response for accepted requests.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    public ChainBuilder<TRequest, TResponse> UseWhen(
        string name,
        Func<TRequest, bool> predicate,
        Func<TRequest, CancellationToken, ValueTask<TResponse>> handler)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(handler);

        return AddHandler(name, ChainNodeKind.Handler, new PredicateHandler(predicate, handler));
    }

    /// <summary>
    /// Appends a nested sub-chain that only runs when <paramref name="predicate"/> matches the request.
    /// </summary>
    /// <remarks>
    /// When the predicate does not match, the request skips the branch entirely and flows to the next
    /// handler of the parent chain. When it does match but no handler of the branch accepts the request,
    /// the request falls through to the next handler of the parent chain as well — unless the branch
    /// configures its own fallback, which then becomes the terminal step of the branch.
    /// The branch is configured immediately and composed at <see cref="Build"/> time, so it costs a
    /// single extra delegate call per request. It counts as one handler towards
    /// <see cref="IChain{TRequest, TResponse}.Count"/>, regardless of how many handlers it contains.
    /// </remarks>
    /// <param name="predicate">Decides whether the request enters the branch.</param>
    /// <param name="configure">Adds the handlers of the branch to the supplied builder.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="predicate"/> or <paramref name="configure"/> is <see langword="null"/>.
    /// </exception>
    public ChainBuilder<TRequest, TResponse> UseBranch(
        Func<TRequest, bool> predicate,
        Action<ChainBuilder<TRequest, TResponse>> configure)
        => UseBranch("branch", predicate, configure);

    /// <summary>
    /// Appends a named nested sub-chain that only runs when <paramref name="predicate"/> matches the
    /// request. It follows the rules of the unnamed overload.
    /// </summary>
    /// <param name="name">The name of the branch.</param>
    /// <param name="predicate">Decides whether the request enters the branch.</param>
    /// <param name="configure">Adds the handlers of the branch to the supplied builder.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    public ChainBuilder<TRequest, TResponse> UseBranch(
        string name,
        Func<TRequest, bool> predicate,
        Action<ChainBuilder<TRequest, TResponse>> configure)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(configure);

        var branch = new ChainBuilder<TRequest, TResponse>();
        configure(branch);
        var branchComposer = branch.CreateComposer();

        _steps.Add(new Step(branch.Describe(name, ChainNodeKind.Branch), (nextHandler, observer) =>
        {
            var branchPipeline = branchComposer(nextHandler, observer);
            return (request, cancellationToken) => predicate(request)
                ? branchPipeline(request, cancellationToken)
                : nextHandler(request, cancellationToken);
        }));

        return this;
    }

    /// <summary>
    /// Sets the terminal step invoked when no handler accepted the request.
    /// Without a fallback the chain throws <see cref="UnhandledRequestException"/> instead.
    /// </summary>
    /// <param name="fallback">The terminal handler.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fallback"/> is <see langword="null"/>.</exception>
    public ChainBuilder<TRequest, TResponse> WithFallback(
        Func<TRequest, CancellationToken, ValueTask<TResponse>> fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);

        // Bound to a NextHandler once, here, so that the composed pipeline calls the fallback
        // directly instead of paying for a wrapper delegate on every unhandled request.
        _fallback = fallback.Invoke;
        return this;
    }

    /// <summary>
    /// Sets the sink that observes every request no handler accepted, for example to store it in a
    /// dead-letter queue.
    /// </summary>
    /// <remarks>
    /// The sink runs before the fallback, or before <see cref="UnhandledRequestException"/> is thrown
    /// when there is none, and does not change the outcome. An exception thrown by the sink
    /// propagates to the caller, so a request is never dropped silently. When the chain is merged into
    /// another one without a fallback of its own, its unhandled requests flow to the parent chain and
    /// are therefore reported to the sink of the parent instead.
    /// </remarks>
    /// <param name="sink">Observes the unhandled request.</param>
    /// <returns>The same builder instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sink"/> is <see langword="null"/>.</exception>
    public ChainBuilder<TRequest, TResponse> WithUnhandledSink(Func<TRequest, CancellationToken, ValueTask> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);

        _unhandledSink = sink;
        return this;
    }

    /// <summary>
    /// Composes the configured handlers into an immutable chain.
    /// </summary>
    /// <returns>The composed chain.</returns>
    public IChain<TRequest, TResponse> Build()
        => new Chain<TRequest, TResponse>(CreateComposer(), _steps.Count, Describe(), _unhandledSink);

    /// <summary>Appends one of the built-in middlewares.</summary>
    /// <param name="name">The name of the middleware.</param>
    /// <param name="handler">The middleware implementation.</param>
    /// <param name="observer">
    /// Receives the name of the handler that produced each response in the remainder of the chain.
    /// </param>
    /// <returns>The same builder instance, for chaining.</returns>
    internal ChainBuilder<TRequest, TResponse> AddMiddleware(
        string name,
        Func<TRequest, NextHandler<TRequest, TResponse>, CancellationToken, ValueTask<TResponse>> handler,
        Action<string>? observer = null)
        => AddHandler(name, ChainNodeKind.Middleware, new DelegateHandler(handler), observer);

    private ChainBuilder<TRequest, TResponse> AddHandler(
        string name,
        ChainNodeKind kind,
        IHandler<TRequest, TResponse> handler,
        Action<string>? handlerObserver = null)
    {
        _steps.Add(new Step(
            new ChainNode(name, kind, false, []),
            (nextHandler, observer) =>
            {
                if (observer is not null)
                    return Observe(name, handler, nextHandler, observer);

                return async (request, cancellationToken) =>
                {
                    var delegated = false;
                    var response = await handler.HandleAsync(
                        request,
                        (nextRequest, nextToken) =>
                        {
                            delegated = true;
                            return nextHandler(nextRequest, nextToken);
                        },
                        cancellationToken).ConfigureAwait(false);

                    if (!delegated)
                    {
                        NotifyActiveHandledObserver(name);
                    }
                    return response;
                };
            },
            handlerObserver));
        return this;
    }

    private ChainNode Describe(string name = "chain", ChainNodeKind kind = ChainNodeKind.Chain)
        => new(name, kind, _fallback is not null, [.. _steps.Select(step => step.Node)]);

    /// <summary>
    /// Snapshots the configured handlers into an open composition: a function turning the step invoked
    /// when no handler accepted the request into the composed pipeline.
    /// </summary>
    /// <returns>The open composition of the configured handlers.</returns>
    private ChainComposer<TRequest, TResponse> CreateComposer()
    {
        var steps = _steps.ToArray();
        var fallback = _fallback;
        var unhandledSink = _unhandledSink;

        return (terminal, observer) =>
        {
            // An observer only sees the steps registered after it, so the observers accumulate from the
            // first step to the last one before the pipeline is composed in the opposite direction.
            var observers = new Action<string>?[steps.Length];
            var current = observer;
            for (var i = 0; i < steps.Length; i++)
            {
                observers[i] = current;
                current += steps[i].Observer;
            }

            var pipeline = fallback is null ? terminal : ComposeFallback(fallback, unhandledSink, current);

            for (var i = steps.Length - 1; i >= 0; i--)
            {
                pipeline = steps[i].Compose(pipeline, observers[i]);
            }

            return pipeline;
        };
    }

    private static NextHandler<TRequest, TResponse> ComposeFallback(
        NextHandler<TRequest, TResponse> fallback,
        Func<TRequest, CancellationToken, ValueTask>? unhandledSink,
        Action<string>? observer)
    {
        return async (request, cancellationToken) =>
        {
            if (unhandledSink is not null)
            {
                await unhandledSink(request, cancellationToken).ConfigureAwait(false);
            }

            var response = await fallback(request, cancellationToken).ConfigureAwait(false);
            observer?.Invoke("fallback");
            if (observer is null)
            {
                NotifyActiveHandledObserver("fallback");
            }
            return response;
        };
    }

    /// <summary>Reports the handler as the one that produced the response unless it delegated.</summary>
    private static NextHandler<TRequest, TResponse> Observe(
        string name,
        IHandler<TRequest, TResponse> handler,
        NextHandler<TRequest, TResponse> nextHandler,
        Action<string> observer)
        => async (request, cancellationToken) =>
        {
            var delegated = false;
            var response = await handler.HandleAsync(
                request,
                (nextRequest, nextToken) =>
                {
                    delegated = true;
                    return nextHandler(nextRequest, nextToken);
                },
                cancellationToken).ConfigureAwait(false);

            if (!delegated)
            {
                NotifyActiveHandledObserver(name);
                if (observer is not null)
                {
                    // Retain legacy static composition observers without relying on them for nested metrics.
                    observer(name);
                }
            }

            return response;
        };

    private sealed record Step(
        ChainNode Node,
        ChainComposer<TRequest, TResponse> Compose,
        Action<string>? Observer = null);

    private sealed class DelegateHandler(
        Func<TRequest, NextHandler<TRequest, TResponse>, CancellationToken, ValueTask<TResponse>> handler)
        : IHandler<TRequest, TResponse>
    {
        public ValueTask<TResponse> HandleAsync(
            TRequest request,
            NextHandler<TRequest, TResponse> nextHandler,
            CancellationToken cancellationToken)
            => handler(request, nextHandler, cancellationToken);
    }

    private sealed class PredicateHandler(
        Func<TRequest, bool> predicate,
        Func<TRequest, CancellationToken, ValueTask<TResponse>> handler)
        : IHandler<TRequest, TResponse>
    {
        public ValueTask<TResponse> HandleAsync(
            TRequest request,
            NextHandler<TRequest, TResponse> nextHandler,
            CancellationToken cancellationToken)
            => predicate(request)
                ? handler(request, cancellationToken)
                : nextHandler(request, cancellationToken);
    }
}
