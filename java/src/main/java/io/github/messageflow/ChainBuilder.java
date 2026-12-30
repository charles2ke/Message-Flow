package io.github.messageflow;

import static io.github.messageflow.Stages.invoke;
import static io.github.messageflow.Stages.unwrap;

import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Objects;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionStage;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.function.BiFunction;
import java.util.function.Consumer;
import java.util.function.Predicate;

/**
 * Builds an immutable {@link Chain} from an ordered set of handlers.
 *
 * @param <T> the type of the request flowing through the chain
 * @param <R> the type of the response produced by the chain
 */
public final class ChainBuilder<T, R> {

    private final List<Step<T, R>> steps = new ArrayList<>();
    private NextHandler<T, R> fallback;
    private UnhandledSink<T> unhandledSink;

    ChainBuilder() {
    }

    /**
     * Appends a handler to the end of the chain.
     *
     * @param handler the handler to append
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code handler} is {@code null}
     */
    public ChainBuilder<T, R> use(Handler<T, R> handler) {
        Objects.requireNonNull(handler, "handler");

        return use(ChainNode.typeName(handler), handler);
    }

    /**
     * Appends a named handler to the end of the chain.
     *
     * @param name    the name identifying the handler in {@link Chain#describe()} and in the metrics;
     *                without it, the simple name of the class is used, or {@code inline} for a lambda
     * @param handler the handler to append
     * @return the same builder instance, for chaining
     * @throws NullPointerException any argument is {@code null}
     */
    public ChainBuilder<T, R> use(String name, Handler<T, R> handler) {
        Objects.requireNonNull(name, "name");
        Objects.requireNonNull(handler, "handler");

        return add(name, ChainNodeKind.HANDLER, handler, null);
    }

    /**
     * Appends every handler of {@code other} to the end of the chain.
     *
     * <p>The merged handlers are composed against the continuation of this chain, so a request the
     * merged handlers do not accept flows to the next handler of this chain — unless {@code other}
     * configures its own fallback, which then becomes the terminal step of the merged segment and the
     * remaining handlers of this chain are never reached. The handlers of {@code other} are
     * snapshotted at merge time, so later changes to {@code other} do not affect this chain, and
     * merging a builder into itself is safe. The merged segment counts as one handler towards
     * {@link Chain#count()}, regardless of how many handlers it contains.
     *
     * @param other the builder whose handlers are appended
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code other} is {@code null}
     */
    public ChainBuilder<T, R> use(ChainBuilder<T, R> other) {
        Objects.requireNonNull(other, "other");

        steps.add(new Step<>(other.describe("chain", ChainNodeKind.CHAIN), other.createComposer(), null));
        return this;
    }

    /**
     * Appends an already built chain to the end of this chain.
     *
     * <p>Chains built by {@link #build()} are re-composed against the continuation of this chain, so a
     * request the merged chain does not accept flows to the next handler of this chain instead of
     * failing with {@link UnhandledRequestException} — unless the merged chain was built with a
     * fallback, which then becomes the terminal step of the merged segment. A custom {@link Chain}
     * implementation cannot be re-composed, so it is executed as-is and terminates the chain. The
     * merged chain counts as one handler towards {@link Chain#count()}, regardless of how many
     * handlers it contains.
     *
     * @param chain the chain to append
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code chain} is {@code null}
     */
    public ChainBuilder<T, R> use(Chain<T, R> chain) {
        Objects.requireNonNull(chain, "chain");

        if (chain instanceof ComposedChain<T, R> composed) {
            steps.add(new Step<>(composed.describe(), composed.composer(), null));
            return this;
        }

        return add(
                ChainNode.typeName(chain),
                ChainNodeKind.EXTERNAL,
                (request, ignoredNextHandler, cancellationToken) -> chain.execute(request, cancellationToken),
                null);
    }

    /**
     * Appends a handler that only runs when {@code predicate} matches the request; otherwise the
     * request flows to the next handler.
     *
     * @param predicate decides whether the handler is responsible for the request
     * @param handler   produces the response for accepted requests
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code predicate} or {@code handler} is {@code null}
     */
    public ChainBuilder<T, R> useWhen(Predicate<T> predicate, NextHandler<T, R> handler) {
        return useWhen("when", predicate, handler);
    }

    /**
     * Appends a named handler that only runs when {@code predicate} matches the request.
     *
     * @param name      the name identifying the handler in {@link Chain#describe()} and in the metrics
     * @param predicate decides whether the handler is responsible for the request
     * @param handler   produces the response for accepted requests
     * @return the same builder instance, for chaining
     * @throws NullPointerException any argument is {@code null}
     * @see #useWhen(Predicate, NextHandler)
     */
    public ChainBuilder<T, R> useWhen(String name, Predicate<T> predicate, NextHandler<T, R> handler) {
        Objects.requireNonNull(predicate, "predicate");
        Objects.requireNonNull(handler, "handler");

        return use(name, (request, nextHandler, cancellationToken) -> predicate.test(request)
                ? handler.handle(request, cancellationToken)
                : nextHandler.handle(request, cancellationToken));
    }

    /**
     * Appends a nested sub-chain that only runs when {@code predicate} matches the request.
     *
     * <p>When the predicate does not match, the request skips the branch entirely and flows to the
     * next handler of the parent chain. When it does match but no handler of the branch accepts the
     * request, the request falls through to the next handler of the parent chain as well — unless the
     * branch configures its own fallback, which then becomes the terminal step of the branch. The
     * branch is configured immediately and composed at {@link #build()} time, so it costs a single
     * extra call per request. It counts as one handler towards {@link Chain#count()}, regardless of
     * how many handlers it contains.
     *
     * @param predicate decides whether the request enters the branch
     * @param configure adds the handlers of the branch to the supplied builder
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code predicate} or {@code configure} is {@code null}
     */
    public ChainBuilder<T, R> useBranch(Predicate<T> predicate, Consumer<ChainBuilder<T, R>> configure) {
        return useBranch("branch", predicate, configure);
    }

    /**
     * Appends a named sub-chain that only runs when {@code predicate} matches the request.
     *
     * @param name      the name identifying the branch in {@link Chain#describe()}
     * @param predicate decides whether the request enters the branch
     * @param configure adds the handlers of the branch to the supplied builder
     * @return the same builder instance, for chaining
     * @throws NullPointerException any argument is {@code null}
     * @see #useBranch(Predicate, Consumer)
     */
    public ChainBuilder<T, R> useBranch(
            String name,
            Predicate<T> predicate,
            Consumer<ChainBuilder<T, R>> configure) {
        Objects.requireNonNull(name, "name");
        Objects.requireNonNull(predicate, "predicate");
        Objects.requireNonNull(configure, "configure");

        var branch = new ChainBuilder<T, R>();
        configure.accept(branch);
        var branchComposer = branch.createComposer();

        steps.add(new Step<>(branch.describe(name, ChainNodeKind.BRANCH), (nextHandler, observer) -> {
            var branchPipeline = branchComposer.compose(nextHandler, observer);
            return (request, cancellationToken, additionalObserver) -> predicate.test(request)
                    ? branchPipeline.handle(request, cancellationToken, additionalObserver)
                    : nextHandler.handle(request, cancellationToken, additionalObserver);
        }, null));

        return this;
    }

    /**
     * Appends a middleware that logs the start, the completion and the failure of every request
     * flowing through the remainder of the chain.
     *
     * <p>Only the chain name and durations are logged; the request itself is never written to the log,
     * so no payload can leak into log storage. Failures are logged at {@link ChainLogLevel#ERROR} and
     * the exception is propagated unchanged.
     *
     * @param logger    the logger receiving the entries
     * @param level     the level used for the start and completion entries
     * @param chainName the name identifying the chain in the log entries
     * @return the same builder instance, for chaining
     * @throws NullPointerException any argument is {@code null}
     */
    public ChainBuilder<T, R> useLogging(ChainLogger logger, ChainLogLevel level, String chainName) {
        Objects.requireNonNull(logger, "logger");
        Objects.requireNonNull(level, "level");
        Objects.requireNonNull(chainName, "chainName");

        return add("logging", ChainNodeKind.MIDDLEWARE, (request, nextHandler, cancellationToken) -> {
            if (logger.isEnabled(level)) {
                logger.log(level, "Executing chain " + chainName + ".", null);
            }

            var timestamp = System.nanoTime();

            CompletionStage<R> stage;
            try {
                stage = nextHandler.handle(request, cancellationToken);
            } catch (RuntimeException exception) {
                logFailure(logger, chainName, timestamp, exception);
                throw exception;
            }

            return stage.whenComplete((response, throwable) -> {
                if (throwable == null) {
                    if (logger.isEnabled(level)) {
                        logger.log(level, "Executed chain " + chainName + " in " + elapsed(timestamp) + " ms.", null);
                    }
                } else {
                    logFailure(logger, chainName, timestamp, unwrap(throwable));
                }
            });
        }, null);
    }

    /**
     * Appends a logging middleware named after the library, using {@link ChainLogLevel#DEBUG}.
     *
     * @param logger the logger receiving the entries
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code logger} is {@code null}
     */
    public ChainBuilder<T, R> useLogging(ChainLogger logger) {
        return useLogging(logger, ChainLogLevel.DEBUG, ChainDiagnostics.TRACER_NAME);
    }

    /**
     * Appends a middleware that wraps the remainder of the chain in a {@link ChainSpan}.
     *
     * <p>Failures mark the span as failed and propagate the exception unchanged. The span is always
     * ended, whether the request succeeded or not.
     *
     * @param tracer       the tracer creating the spans
     * @param spanName     the name of the created span
     * @param requestType  the request type reported on the span, may be {@code null}
     * @param responseType the response type reported on the span, may be {@code null}
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code tracer} or {@code spanName} is {@code null}
     * @throws IllegalArgumentException {@code spanName} is empty
     */
    public ChainBuilder<T, R> useTracing(
            ChainTracer tracer,
            String spanName,
            String requestType,
            String responseType) {
        Objects.requireNonNull(tracer, "tracer");
        Objects.requireNonNull(spanName, "spanName");
        if (spanName.isEmpty()) {
            throw new IllegalArgumentException("spanName must not be empty.");
        }

        return add("tracing", ChainNodeKind.MIDDLEWARE, (request, nextHandler, cancellationToken) -> {
            var span = Objects.requireNonNull(
                    tracer.startSpan(spanName, requestType, responseType),
                    "ChainTracer.startSpan must not return null");

            CompletionStage<R> stage;
            try {
                stage = nextHandler.handle(request, cancellationToken);
            } catch (RuntimeException exception) {
                span.setError(exception);
                span.close();
                throw exception;
            }

            return stage.whenComplete((response, throwable) -> {
                if (throwable == null) {
                    span.setOk();
                } else {
                    span.setError(unwrap(throwable));
                }

                span.close();
            });
        }, null);
    }

    /**
     * Appends a tracing middleware using the default span name and the given types.
     *
     * @param tracer       the tracer creating the spans
     * @param requestType  the request type reported on the span
     * @param responseType the response type reported on the span
     * @return the same builder instance, for chaining
     * @throws NullPointerException any argument is {@code null}
     */
    public ChainBuilder<T, R> useTracing(ChainTracer tracer, Class<T> requestType, Class<R> responseType) {
        Objects.requireNonNull(requestType, "requestType");
        Objects.requireNonNull(responseType, "responseType");

        return useTracing(tracer, ChainDiagnostics.EXECUTE_SPAN_NAME, requestType.getName(), responseType.getName());
    }

    /**
     * Appends a middleware that records the metrics of the remainder of the chain.
     *
     * <p>Every request is recorded with its outcome and duration, and every response with the name of
     * the handler that produced it. The request itself is never recorded.
     *
     * @param metrics   receives the measurements
     * @param chainName the name identifying the chain
     * @return the same builder instance, for chaining
     * @throws NullPointerException any argument is {@code null}
     */
    public ChainBuilder<T, R> useMetrics(ChainMetrics metrics, String chainName) {
        Objects.requireNonNull(metrics, "metrics");
        Objects.requireNonNull(chainName, "chainName");

        return add("metrics", ChainNodeKind.MIDDLEWARE, (request, nextHandler, cancellationToken) -> {
            var timestamp = System.nanoTime();
            return invoke(() -> nextHandler.handle(request, cancellationToken))
                    .whenComplete((response, throwable) -> metrics.recordRequest(
                            chainName,
                            ChainOutcome.of(throwable),
                            Duration.ofNanos(System.nanoTime() - timestamp)));
        }, handlerName -> metrics.recordHandled(chainName, handlerName));
    }

    /**
     * Appends a metrics middleware named after the library.
     *
     * @param metrics receives the measurements
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code metrics} is {@code null}
     */
    public ChainBuilder<T, R> useMetrics(ChainMetrics metrics) {
        return useMetrics(metrics, ChainDiagnostics.TRACER_NAME);
    }

    /**
     * Appends a middleware that fails with {@link RequestValidationException} when a request is
     * invalid, before the remainder of the chain runs.
     *
     * <p>Every validator runs, in order, and their errors are aggregated.
     *
     * @param validators return the errors of the request, empty when it is valid
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code validators} or one of them is {@code null}
     */
    public ChainBuilder<T, R> useValidation(List<Validator<T>> validators) {
        return useValidation(validators, (request, errors) -> {
            throw new RequestValidationException(errors);
        });
    }

    /**
     * Appends a middleware that answers invalid requests instead of the remainder of the chain.
     *
     * <p>Every validator runs, in order, and their errors are aggregated.
     *
     * @param validators return the errors of the request, empty when it is valid
     * @param onInvalid  creates the response of an invalid request from its errors
     * @return the same builder instance, for chaining
     * @throws NullPointerException any argument, or one of the validators, is {@code null}
     */
    public ChainBuilder<T, R> useValidation(
            List<Validator<T>> validators,
            BiFunction<T, List<ValidationError>, R> onInvalid) {
        Objects.requireNonNull(onInvalid, "onInvalid");
        var snapshot = List.copyOf(validators);

        return add("validation", ChainNodeKind.MIDDLEWARE, (request, nextHandler, cancellationToken) -> {
            CompletionStage<List<ValidationError>> validation =
                    CompletableFuture.completedFuture(new ArrayList<>());
            for (var validator : snapshot) {
                validation = validation.thenCompose(errors -> validator
                        .validate(request, cancellationToken)
                        .thenApply(found -> {
                            errors.addAll(found);
                            return errors;
                        }));
            }

            return validation.thenCompose(errors -> errors.isEmpty()
                    ? nextHandler.handle(request, cancellationToken)
                    : CompletableFuture.completedFuture(onInvalid.apply(request, List.copyOf(errors))));
        }, null);
    }

    /**
     * Appends a middleware that fails with {@link ChainTimeoutException} when the remainder of the
     * chain takes too long.
     *
     * <p>When the timeout elapses the token received by the remainder of the chain is cancelled. A
     * handler that ignores its token is abandoned: it keeps running and its outcome is discarded. A
     * handler that blocks the calling thread instead of returning its stage cannot be timed out.
     * Register the retry before the timeout to limit each attempt, or after it to limit all the
     * attempts together.
     *
     * @param timeout the time the remainder of the chain has to complete
     * @return the same builder instance, for chaining
     * @throws NullPointerException     {@code timeout} is {@code null}
     * @throws IllegalArgumentException {@code timeout} is not positive
     */
    public ChainBuilder<T, R> useTimeout(Duration timeout) {
        Objects.requireNonNull(timeout, "timeout");
        if (timeout.isNegative() || timeout.isZero()) {
            throw new IllegalArgumentException("timeout must be positive.");
        }
        var nanoseconds = timeout.toNanos();

        return add("timeout", ChainNodeKind.MIDDLEWARE, (request, nextHandler, cancellationToken) -> {
            var source = new CancellationTokenSource(cancellationToken);
            var result = new CompletableFuture<R>();

            // Completing the timer releases its scheduled task. The timeout is reported on another
            // thread, so the continuations of the caller never run on the shared timer thread.
            var timer = new CompletableFuture<Void>();
            timer.orTimeout(nanoseconds, TimeUnit.NANOSECONDS).exceptionallyAsync(elapsed -> {
                source.cancel();
                result.completeExceptionally(new ChainTimeoutException(timeout));
                return null;
            });

            invoke(() -> nextHandler.handle(request, source.token())).whenComplete((response, throwable) -> {
                if (timer.complete(null)) {
                    if (throwable == null) {
                        result.complete(response);
                    } else {
                        result.completeExceptionally(unwrap(throwable));
                    }
                }
            });
            return result;
        }, null);
    }

    /**
     * Appends a middleware that executes the remainder of the chain again when it fails.
     *
     * <p>The last failure is reported unchanged. Nothing is retried once the token is cancelled; a
     * token cancelled during a delay is noticed when the delay ends. The handlers after the middleware
     * can run several times for one request, so they must be idempotent.
     *
     * @param options the number of attempts, the delays and the failures to retry
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code options} is {@code null}
     */
    public ChainBuilder<T, R> useRetry(RetryOptions options) {
        Objects.requireNonNull(options, "options");

        return add("retry", ChainNodeKind.MIDDLEWARE, (request, nextHandler, cancellationToken) ->
                attempt(1, options, request, nextHandler, cancellationToken), null);
    }

    /**
     * Appends a middleware that fails with {@link CircuitOpenException} while the circuit is open.
     *
     * @param circuitBreaker the breaker, shared by every chain calling the same dependency
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code circuitBreaker} is {@code null}
     */
    public ChainBuilder<T, R> useCircuitBreaker(CircuitBreaker circuitBreaker) {
        Objects.requireNonNull(circuitBreaker, "circuitBreaker");

        return add("circuitBreaker", ChainNodeKind.MIDDLEWARE, (request, nextHandler, cancellationToken) ->
                invoke(() -> {
                    var permit = circuitBreaker.enter();
                    return invoke(() -> nextHandler.handle(request, cancellationToken))
                            .whenComplete((response, throwable) -> {
                                if (throwable == null) {
                                    circuitBreaker.succeed(permit);
                                } else {
                                    circuitBreaker.fail(permit, unwrap(throwable));
                                }
                            });
                }), null);
    }

    /**
     * Sets the sink observing every request no handler accepted, for example a dead-letter queue.
     *
     * <p>The sink runs before the fallback, or before the chain fails with
     * {@link UnhandledRequestException} when there is none, and does not change the outcome. A failure
     * of the sink propagates, so a request is never dropped silently. When the chain is merged into
     * another one without a fallback of its own, its unhandled requests flow to the parent chain and
     * are therefore reported to the sink of the parent instead.
     *
     * @param sink observes the request
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code sink} is {@code null}
     */
    public ChainBuilder<T, R> withUnhandledSink(UnhandledSink<T> sink) {
        this.unhandledSink = Objects.requireNonNull(sink, "sink");
        return this;
    }

    /**
     * Sets the terminal step invoked when no handler accepted the request. Without a fallback the
     * chain fails with {@link UnhandledRequestException} instead.
     *
     * @param fallback the terminal handler
     * @return the same builder instance, for chaining
     * @throws NullPointerException {@code fallback} is {@code null}
     */
    public ChainBuilder<T, R> withFallback(NextHandler<T, R> fallback) {
        Objects.requireNonNull(fallback, "fallback");

        this.fallback = fallback;
        return this;
    }

    /**
     * Composes the configured handlers into an immutable chain.
     *
     * @return the composed chain
     */
    public Chain<T, R> build() {
        return new ComposedChain<>(
                createComposer(), steps.size(), describe("chain", ChainNodeKind.CHAIN), unhandledSink);
    }

    /**
     * Snapshots the configured handlers into an open composition: a function turning the step invoked
     * when no handler accepted the request into the composed pipeline.
     *
     * @return the open composition of the configured handlers
     */
    private ChainComposer<T, R> createComposer() {
        var snapshot = List.copyOf(steps);
        var snapshotFallback = fallback;
        var snapshotSink = unhandledSink;

        return (terminal, observer) -> {
            // An observer only sees the steps registered after it, so the observers accumulate from
            // the first step to the last one before composing in the opposite direction.
            var observers = new ArrayList<Consumer<String>>(snapshot.size());
            var last = observer;
            var localLast = (Consumer<String>) null;
            for (var step : snapshot) {
                observers.add(last);
                last = combine(last, step.observer());
                localLast = combine(localLast, step.observer());
            }

            var localObserver = localLast;
            var finalTerminal = terminal;
            var finalLast = last;
            ChainNextHandler<T, R> pipeline;
            if (snapshotFallback == null) {
                pipeline = (request, cancellationToken, additionalObserver) ->
                        finalTerminal.handle(request, cancellationToken,
                                combine(localObserver, additionalObserver));
            } else {
                pipeline = (request, cancellationToken, additionalObserver) ->
                        composeFallback(snapshotFallback, snapshotSink,
                                combine(finalLast, additionalObserver))
                                .handle(request, cancellationToken, null);
            }

            for (var i = snapshot.size() - 1; i >= 0; i--) {
                pipeline = snapshot.get(i).composer().compose(pipeline, observers.get(i));
            }

            return pipeline;
        };
    }

    /** Appends a step; {@code handlerObserver} observes the steps registered after it. */
    private ChainBuilder<T, R> add(
            String name,
            ChainNodeKind kind,
            Handler<T, R> handler,
            Consumer<String> handlerObserver) {
        steps.add(new Step<>(
                new ChainNode(name, kind, false, List.of()),
                (nextHandler, observer) -> observe(name, handler, nextHandler, observer),
                handlerObserver));
        return this;
    }

    private ChainNode describe(String name, ChainNodeKind kind) {
        return new ChainNode(name, kind, fallback != null, steps.stream().map(Step::node).toList());
    }

    private static <T, R> CompletionStage<R> attempt(
            int attempt,
            RetryOptions options,
            T request,
            NextHandler<T, R> nextHandler,
            CancellationToken cancellationToken) {
        return invoke(() -> nextHandler.handle(request, cancellationToken)).exceptionallyCompose(throwable -> {
            var failure = unwrap(throwable);
            if (attempt >= options.maxAttempts()
                    || cancellationToken.isCancellationRequested()
                    || !options.shouldRetry().test(failure)) {
                return CompletableFuture.failedFuture(failure);
            }

            var delay = CompletableFuture.delayedExecutor(
                    options.getDelay(attempt).toNanos(), TimeUnit.NANOSECONDS);
            return CompletableFuture
                    .runAsync(cancellationToken::throwIfCancellationRequested, delay)
                    .thenCompose(ignored ->
                            attempt(attempt + 1, options, request, nextHandler, cancellationToken));
        });
    }

    /** Reports the requests reaching the fallback to the sink and to the observer. */
    private static <T, R> ChainNextHandler<T, R> composeFallback(
            NextHandler<T, R> fallback,
            UnhandledSink<T> sink,
            Consumer<String> observer) {
        return (request, cancellationToken, additionalObserver) -> {
            var combined = combine(observer, additionalObserver);
            if (sink != null) {
                return sink.observe(request, cancellationToken)
                        .thenCompose(ignored -> fallback.handle(request, cancellationToken))
                        .thenApply(value -> {
                            if (combined != null) combined.accept("fallback");
                            return value;
                        });
            }
            return fallback.handle(request, cancellationToken).thenApply(value -> {
                if (combined != null) combined.accept("fallback");
                return value;
            });
        };
    }

    /** Reports the handler as the one that produced the response unless it delegated. */
    private static <T, R> ChainNextHandler<T, R> observe(
            String name,
            Handler<T, R> handler,
            ChainNextHandler<T, R> nextHandler,
            Consumer<String> observer) {
        NextHandler<T, R> untracked = (request, cancellationToken) ->
                nextHandler.handle(request, cancellationToken, null);
        return (request, cancellationToken, additionalObserver) -> {
            if (observer == null && additionalObserver == null) {
                return handler.handle(request, untracked, cancellationToken);
            }

            var delegated = new AtomicBoolean();
            NextHandler<T, R> tracked = (nextRequest, nextToken) -> {
                delegated.set(true);
                return nextHandler.handle(nextRequest, nextToken, additionalObserver);
            };

            return handler.handle(request, tracked, cancellationToken).thenApply(response -> {
                if (!delegated.get()) {
                    var combined = combine(observer, additionalObserver);
                    if (combined != null) combined.accept(name);
                }
                return response;
            });
        };
    }

    private static Consumer<String> combine(Consumer<String> first, Consumer<String> second) {
        if (first == null) {
            return second;
        }
        return second == null ? first : first.andThen(second);
    }

    private static void logFailure(ChainLogger logger, String chainName, long timestamp, Throwable throwable) {
        if (logger.isEnabled(ChainLogLevel.ERROR)) {
            logger.log(
                    ChainLogLevel.ERROR,
                    "Chain " + chainName + " failed after " + elapsed(timestamp) + " ms.",
                    throwable);
        }
    }

    private static String elapsed(long timestamp) {
        var elapsedMilliseconds = (System.nanoTime() - timestamp) / 1_000_000d;
        return String.format(Locale.ROOT, "%.3f", elapsedMilliseconds);
    }

    private record Step<T, R>(ChainNode node, ChainComposer<T, R> composer, Consumer<String> observer) {
    }
}
