package io.github.messageflow;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertInstanceOf;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import java.util.concurrent.CancellationException;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionStage;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.Flow;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;
import java.util.concurrent.atomic.AtomicReference;
import org.junit.jupiter.api.Nested;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.Timeout;

@Timeout(30)
class FeaturesTest {

    private static final CancellationToken NONE = CancellationToken.none();

    @Nested
    class Introspection {

        @Test
        void namesTheStepsAfterTheirClass() {
            var chain = Chain.<Integer, String>create()
                    .use(new SmallOrderHandler())
                    .use((request, next, token) -> next.handle(request, token))
                    .use(new Handler<>() {
                        @Override
                        public CompletionStage<String> handle(
                                Integer request, NextHandler<Integer, String> next, CancellationToken token) {
                            return next.handle(request, token);
                        }
                    })
                    .useWhen(request -> true, (request, token) -> completed("a"))
                    .useBranch(request -> true, branch -> { })
                    .use(new CustomChain())
                    .build();

            assertEquals(
                    List.of("SmallOrderHandler", "inline", "inline", "when", "branch", "CustomChain"),
                    chain.describe().children().stream().map(ChainNode::name).toList());
            assertFalse(chain.describe().toMermaid().contains("unhandled"));
            assertEquals("small", join(chain.execute(1)));
        }

        @Test
        void describesCustomChainsAsExternal() {
            var chain = new CustomChain();

            assertEquals(
                    new ChainNode("CustomChain", ChainNodeKind.EXTERNAL, false, List.of()), chain.describe());
            assertEquals("custom", join(Chain.<Integer, String>create().use(chain).build().execute(1)));
        }

        @Test
        void escapesNamesInJson() {
            var node = new ChainNode("a\"b\\c\nd", ChainNodeKind.CHAIN, false, List.of());

            assertEquals(
                    "{\"name\":\"a\\\"b\\\\c\\u000ad\",\"kind\":\"chain\",\"hasFallback\":false,\"children\":[]}",
                    node.toJson());
        }
    }

    @Nested
    class Metrics {

        @Test
        void nestedMetricsObserveTheSameHandler() {
            var metrics = new RecordingMetrics();
            var chain = Chain.<String, String>create()
                    .useMetrics(metrics, "outer")
                    .useMetrics(metrics, "inner")
                    .withFallback((request, token) -> completed(request))
                    .build();

            join(chain.execute("a"));

            assertEquals(
                    List.of("outer:fallback", "inner:fallback", "inner:COMPLETED", "outer:COMPLETED"),
                    metrics.entries);
        }

        @Test
        void branchMetricsFallThroughToTheParentHandler() {
            var metrics = new RecordingMetrics();
            var chain = Chain.<Integer, String>create()
                    .useMetrics(metrics, "parent")
                    .useBranch(
                            request -> request > 10,
                            branch -> branch
                                    .useMetrics(metrics, "branch")
                                    .useWhen(
                                            "branch-handler",
                                            request -> false,
                                            (request, token) -> completed("branch")))
                    .use("parent-handler", (request, next, token) -> completed("parent"))
                    .build();

            assertEquals("parent", join(chain.execute(20)));

            assertEquals(
                    List.of(
                            "parent:parent-handler",
                            "branch:parent-handler",
                            "branch:COMPLETED",
                            "parent:COMPLETED"),
                    metrics.entries);
        }

        @Test
        void branchMetricsTrackParentHandlersWithoutParentMetrics() {
            var metrics = new RecordingMetrics();
            var chain = Chain.<Integer, String>create()
                    .useBranch(request -> true, branch -> branch.useMetrics(metrics, "branch"))
                    .use("middleware", (request, next, token) -> next.handle(request, token))
                    .use("parent-handler", (request, next, token) -> completed("parent"))
                    .build();

            assertEquals("parent", join(chain.execute(20)));
            assertEquals(List.of("branch:parent-handler", "branch:COMPLETED"), metrics.entries);
        }

        @Test
        void skippedBranchDoesNotNotifyBranchMetrics() {
            var metrics = new RecordingMetrics();
            var chain = Chain.<Integer, String>create()
                    .useMetrics(metrics, "parent")
                    .useBranch(
                            request -> false,
                            branch -> branch
                                    .useMetrics(metrics, "branch")
                                    .useWhen(
                                            "branch-handler",
                                            request -> true,
                                            (request, token) -> completed("branch")))
                    .withFallback((request, token) -> completed("fallback"))
                    .build();

            assertEquals("fallback", join(chain.execute(20)));

            assertEquals(
                    List.of("parent:fallback", "parent:COMPLETED"),
                    metrics.entries);
        }

        @Test
        void mergedMetricsFallThroughToTheParentFallback() {
            var metrics = new RecordingMetrics();
            var fragment = Chain.<Integer, String>create()
                    .useMetrics(metrics, "fragment")
                    .useWhen(
                            "fragment-handler",
                            request -> request == 1,
                            (request, token) -> completed("fragment"));
            var chain = Chain.<Integer, String>create()
                    .useMetrics(metrics, "parent")
                    .use(fragment)
                    .withFallback((request, token) -> completed("fallback"))
                    .build();

            assertEquals("fallback", join(chain.execute(2)));

            assertEquals(
                    List.of(
                            "parent:fallback",
                            "fragment:fallback",
                            "fragment:COMPLETED",
                            "parent:COMPLETED"),
                    metrics.entries);
        }

        @Test
        void recordsCancelledRequests() {
            var metrics = new RecordingMetrics();
            var source = new CancellationTokenSource();
            source.cancel();
            var chain = Chain.<String, String>create()
                    .useMetrics(metrics)
                    .withFallback((request, token) -> {
                        token.throwIfCancellationRequested();
                        return completed(request);
                    })
                    .build();

            assertFails(CancellationException.class, chain.execute("a", source.token()));

            assertEquals(List.of("MessageFlow:CANCELLED"), metrics.entries);
        }
    }

    @Nested
    class Sink {

        @Test
        void propagatesItsFailure() {
            var chain = Chain.<String, String>create()
                    .withUnhandledSink((request, token) ->
                            CompletableFuture.failedFuture(new IllegalStateException("queue is down")))
                    .withFallback((request, token) -> completed(request))
                    .build();

            assertEquals(
                    "queue is down", assertFails(IllegalStateException.class, chain.execute("a")).getMessage());
        }

        @Test
        void ofTheParentReceivesTheRequestsOfMergedFragments() {
            var log = new ArrayList<String>();
            var fragment = Chain.<String, String>create().withUnhandledSink((request, token) -> {
                log.add("fragment");
                return completed(null);
            });
            var chain = Chain.<String, String>create()
                    .use(fragment)
                    .withUnhandledSink((request, token) -> {
                        log.add("parent");
                        return completed(null);
                    })
                    .build();

            assertFails(UnhandledRequestException.class, chain.execute("a"));

            assertEquals(List.of("parent"), log);
        }
    }

    @Nested
    class Timeouts {

        @Test
        void doNotChangeTheOutcomeOfFastHandlers() {
            var chain = Chain.<String, String>create()
                    .useTimeout(Duration.ofMinutes(1))
                    .withFallback(FeaturesTest::failOrEcho)
                    .build();

            assertEquals("a", join(chain.execute("a")));
            assertFails(BoomException.class, chain.execute("fail"));
        }

        @Test
        void cancelTheTokenAndDiscardTheOutcome() {
            var received = new AtomicReference<CancellationToken>();
            var pending = new CompletableFuture<String>();
            var timeout = Duration.ofMillis(5);
            var chain = Chain.<String, String>create()
                    .useTimeout(timeout)
                    .withFallback((request, token) -> {
                        received.set(token);
                        return pending;
                    })
                    .build();
            var execution = chain.execute("a");

            assertEquals(timeout, assertFails(ChainTimeoutException.class, execution).timeout());
            assertTrue(received.get().isCancellationRequested());

            pending.complete("too late");
            assertFails(ChainTimeoutException.class, execution);
        }

        @Test
        void discardLateFailureAfterTimeout() {
            var pending = new CompletableFuture<String>();
            var chain = Chain.<String, String>create()
                    .useTimeout(Duration.ofMillis(5))
                    .withFallback((request, token) -> pending)
                    .build();
            var execution = chain.execute("a");

            assertFails(ChainTimeoutException.class, execution);
            pending.completeExceptionally(new IllegalStateException("too late"));
            assertFails(ChainTimeoutException.class, execution);
        }

        @Test
        void linkTheTokenToTheOneOfTheCaller() {
            var source = new CancellationTokenSource();
            var chain = Chain.<String, String>create()
                    .useTimeout(Duration.ofMinutes(1))
                    .withFallback((request, token) -> {
                        assertFalse(token.isCancellationRequested());
                        source.cancel();
                        token.throwIfCancellationRequested();
                        return completed(request);
                    })
                    .build();

            assertFails(CancellationException.class, chain.execute("a", source.token()));
        }
    }

    @Nested
    class Retries {

        @Test
        void stopOnceTheTokenIsCancelled() {
            var source = new CancellationTokenSource();
            var attempts = new AtomicInteger();
            var chain = Chain.<String, String>create()
                    .useRetry(RetryOptions.defaults())
                    .withFallback((request, token) -> {
                        attempts.incrementAndGet();
                        source.cancel();
                        throw new BoomException();
                    })
                    .build();

            assertFails(BoomException.class, chain.execute("a", source.token()));
            assertEquals(1, attempts.get());
        }

        @Test
        void noticeATokenCancelledDuringTheDelay() {
            var source = new CancellationTokenSource();
            var delay = Duration.ofMillis(50);
            var chain = Chain.<String, String>create()
                    .useRetry(RetryOptions.defaults().withBackoff(delay, delay, 1).withJitter(0))
                    .withFallback(FeaturesTest::failOrEcho)
                    .build();

            var execution = chain.execute("fail", source.token());
            source.cancel();

            assertFails(CancellationException.class, execution);
        }

        @Test
        void onlyHappenForTheSelectedFailures() {
            var attempts = new AtomicInteger();
            var chain = Chain.<String, String>create()
                    .useRetry(RetryOptions.defaults()
                            .withShouldRetry(failure -> !(failure instanceof BoomException)))
                    .withFallback((request, token) -> {
                        attempts.incrementAndGet();
                        return failOrEcho(request, token);
                    })
                    .build();

            assertFails(BoomException.class, chain.execute("fail"));
            assertEquals(1, attempts.get());
        }

        @Test
        void validateTheirOptions() {
            var options = RetryOptions.defaults();
            var second = Duration.ofSeconds(1);

            assertInvalid(() -> options.withMaxAttempts(0));
            assertInvalid(() -> options.withBackoff(second.negated(), second, 1));
            assertInvalid(() -> options.withBackoff(second, second.negated(), 1));
            assertInvalid(() -> options.withBackoff(second, second, Double.NaN));
            assertInvalid(() -> options.withJitter(-0.1));
            assertInvalid(() -> options.withJitter(1.1));
            assertInvalid(() -> options.getDelay(0));
            assertEquals(Duration.ofSeconds(30), options.withJitter(0).getDelay(5000));

            var jittered = options.getDelay(1).toMillis();
            assertTrue(jittered >= 100 && jittered <= 200);
        }
    }

    @Nested
    class CircuitBreakers {

        private final AtomicLong time = new AtomicLong();
        private final CircuitBreaker breaker = new CircuitBreaker(2, Duration.ofNanos(10), time::get);
        private final Chain<String, String> chain = Chain.<String, String>create()
                .useCircuitBreaker(breaker)
                .withFallback(FeaturesTest::failOrEcho)
                .build();

        private void fail() {
            assertFails(BoomException.class, chain.execute("fail"));
        }

        private Chain<String, String> pendingChain(CompletableFuture<String> pending) {
            return Chain.<String, String>create()
                    .useCircuitBreaker(breaker)
                    .withFallback((request, token) -> pending)
                    .build();
        }

        @Test
        void closeAfterASuccessfulProbe() {
            fail();
            fail();
            assertEquals(CircuitState.OPEN, breaker.state());

            time.set(10);
            assertEquals(CircuitState.HALF_OPEN, breaker.state());
            assertEquals("a", join(chain.execute("a")));
            assertEquals(CircuitState.CLOSED, breaker.state());
        }

        @Test
        void openAgainAfterAFailedProbe() {
            fail();
            fail();
            time.set(10);
            fail();

            assertEquals(CircuitState.OPEN, breaker.state());
            assertFails(CircuitOpenException.class, chain.execute("a"));
        }

        @Test
        void countConsecutiveFailuresOnly() {
            fail();
            join(chain.execute("a"));
            fail();

            assertEquals(CircuitState.CLOSED, breaker.state());
        }

        @Test
        void executeASingleProbeReleasedWhenItIsCancelled() {
            fail();
            fail();
            time.set(10);
            var pending = new CompletableFuture<String>();
            var probe = pendingChain(pending).execute("a");

            assertFails(CircuitOpenException.class, chain.execute("b"));
            pending.cancel(false);
            assertFails(CancellationException.class, probe);

            assertEquals(CircuitState.HALF_OPEN, breaker.state());
            assertEquals("a", join(chain.execute("a")));
        }

        @Test
        void ignoreRequestsStartedBeforeATransition() {
            var success = new CompletableFuture<String>();
            var failure = new CompletableFuture<String>();
            var late = pendingChain(success).execute("a");
            pendingChain(failure).execute("a");
            fail();
            fail();
            time.set(10);

            assertEquals(CircuitState.HALF_OPEN, breaker.state());
            failure.completeExceptionally(new BoomException());
            success.complete("late");

            assertEquals("late", join(late));
            assertEquals(CircuitState.HALF_OPEN, breaker.state());
        }
    }

    @Nested
    class Notifications {

        @Test
        void parallelHandlersRunConcurrently() {
            var both = new CompletableFuture<Void>();
            var arrived = new AtomicInteger();
            NotificationHandler<String> meet = (notification, token) -> {
                if (arrived.incrementAndGet() == 2) {
                    both.complete(null);
                }
                return both;
            };

            join(new NotificationPublisher<>(List.of(meet, meet), PublishStrategy.PARALLEL).publish("a"));

            assertEquals(2, arrived.get());
        }

        @Test
        void cancellationTakesPrecedenceOverFailures() {
            for (var strategy :
                    List.of(PublishStrategy.PARALLEL, PublishStrategy.SEQUENTIAL_CONTINUE_ON_ERROR)) {
                var source = new CancellationTokenSource();
                var publisher = new NotificationPublisher<String>(List.of((notification, token) -> {
                    source.cancel();
                    throw new BoomException();
                }), strategy);

                assertFails(CancellationException.class, publisher.publish("a", source.token()));
            }
        }

        @Test
        void stopBetweenHandlersOnceCancelled() {
            var source = new CancellationTokenSource();
            var log = new ArrayList<String>();
            var publisher = new NotificationPublisher<String>(List.of(
                    (notification, token) -> {
                        log.add("first");
                        source.cancel();
                        return completed(null);
                    },
                    (notification, token) -> {
                        log.add("second");
                        return completed(null);
                    }));

            assertFails(CancellationException.class, publisher.publish("a", source.token()));
            assertEquals(List.of("first"), log);
        }
    }

    @Nested
    class Responses {

        @Test
        void canBeOmitted() {
            var received = new ArrayList<String>();
            var chain = Chain.<String, Void>create()
                    .withFallback((request, token) ->
                            CompletableFuture.runAsync(() -> received.add(request), Runnable::run))
                    .build();

            assertNull(join(chain.execute("a")));
            assertEquals(List.of("a"), received);
        }

        @Test
        void canBeStreamed() {
            var chain = streamingChain(new AtomicReference<>());
            var subscriber = new CollectingSubscriber(null);

            join(ChainStreams.stream(chain, 3, NONE)).subscribe(subscriber);

            assertEquals(List.of(0, 1, 2), join(subscriber.result));
        }

        @Test
        void stopStreamingOnceCancelled() {
            var upstream = new AtomicReference<IterableSubscription>();
            var source = new CancellationTokenSource();
            var subscriber = new CollectingSubscriber(source);

            join(ChainStreams.stream(streamingChain(upstream), 5, source.token())).subscribe(subscriber);

            assertFails(CancellationException.class, subscriber.result);
            assertEquals(List.of(0), subscriber.items);
            assertTrue(upstream.get().cancelled);
            assertEquals(1, subscriber.signals.get());
        }

        @Test
        void stopStreamingWhenAlreadyCancelledAtSubscription() {
            var upstream = new AtomicReference<IterableSubscription>();
            var source = new CancellationTokenSource();
            source.cancel();
            var subscriber = new CollectingSubscriber(null);

            join(ChainStreams.stream(streamingChain(upstream), 5, source.token())).subscribe(subscriber);

            assertFails(CancellationException.class, subscriber.result);
            assertTrue(upstream.get().cancelled);
            assertTrue(subscriber.items.isEmpty());
            assertEquals(1, subscriber.signals.get());
        }

        @Test
        void stopStreamingWhenCancelledBeforeCompletion() {
            var source = new CancellationTokenSource();
            var upstreamCancelled = new AtomicBoolean();
            Chain<Integer, Flow.Publisher<Integer>> chain = Chain.<Integer, Flow.Publisher<Integer>>create()
                    .use((request, next, token) -> completed(subscriber -> subscriber.onSubscribe(
                            new Flow.Subscription() {
                                @Override
                                public void request(long count) {
                                    source.cancel();
                                    subscriber.onComplete();
                                }

                                @Override
                                public void cancel() {
                                    upstreamCancelled.set(true);
                                }
                            })))
                    .build();
            var subscriber = new CollectingSubscriber(null);

            join(ChainStreams.stream(chain, 1, source.token())).subscribe(subscriber);

            assertFails(CancellationException.class, subscriber.result);
            assertTrue(upstreamCancelled.get());
            assertTrue(subscriber.items.isEmpty());
            assertEquals(1, subscriber.signals.get());
        }

        @Test
        void propagateTheFailuresOfTheStream() {
            var subscriber = new CollectingSubscriber(null);

            join(ChainStreams.stream(streamingChain(new AtomicReference<>()), -1, NONE)).subscribe(subscriber);

            assertFails(BoomException.class, subscriber.result);
            assertFails(
                    UnhandledRequestException.class,
                    ChainStreams.stream(streamingChain(new AtomicReference<>()), 0, NONE));
        }

        private Chain<Integer, Flow.Publisher<Integer>> streamingChain(
                AtomicReference<IterableSubscription> upstream) {
            return Chain.<Integer, Flow.Publisher<Integer>>create()
                    .useWhen(request -> request != 0, (request, token) -> completed(subscriber -> {
                        upstream.set(new IterableSubscription(subscriber, request));
                        subscriber.onSubscribe(upstream.get());
                    }))
                    .build();
        }
    }

    @Nested
    class Registry {

        private HandlerRegistry<Integer, String> scan(String chain) {
            return new HandlerRegistry<Integer, String>().scan(getClass().getClassLoader(), chain);
        }

        @Test
        void scansTheDeclaredHandlersOfAChain() {
            var registry = scan("orders");

            assertEquals(
                    List.of(
                            new HandlerRegistration("small", -1, Optional.of(SmallOrderHandler.class)),
                            new HandlerRegistration(
                                    LargeOrderHandler.class.getName(), 10, Optional.of(LargeOrderHandler.class))),
                    registry.registrations());
            assertEquals(
                    LargeOrderHandler.class.getName(),
                    assertThrows(
                            DuplicateHandlerException.class,
                            () -> registry.scan(getClass().getClassLoader(), "orders")).handlerName());
            assertEquals(List.of(), scan("default").registrations());
        }

        @Test
        void resolvesTheClassesWhenItIsApplied() {
            var created = scan("orders").applyTo(Chain.create()).build();
            var resolved = scan("orders").applyTo(Chain.create(), new HandlerResolver() {
                @Override
                public <H> H resolve(Class<H> type) {
                    return type.cast(type == SmallOrderHandler.class
                            ? new SmallOrderHandler("resolved")
                            : new LargeOrderHandler());
                }
            }).build();

            assertEquals("small", join(created.execute(1)));
            assertEquals("large", join(created.execute(500)));
            assertEquals("resolved", join(resolved.execute(1)));
        }

        @Test
        void reportsClassesThatCannotBeCreated() {
            var registry = new HandlerRegistry<Integer, String>()
                    .addTypes(List.of(DependentHandler.class), "dependent");

            assertThrows(IllegalStateException.class, () -> registry.applyTo(Chain.create()));
            assertThrows(
                    ClassCastException.class,
                    () -> registry.addTypes(List.of(NotAHandler.class), "dependent"));
        }

        @Test
        void sortsByNameAtTheSamePosition() {
            Handler<Integer, String> handler = new SmallOrderHandler();
            var registry = new HandlerRegistry<Integer, String>().add("b", handler).add("a", handler);

            assertEquals(
                    List.of("a", "b"),
                    registry.registrations().stream().map(HandlerRegistration::name).toList());
        }
    }

    @Test
    void rejectsInvalidArguments() {
        var builder = Chain.<String, String>create();

        assertInvalid(() -> builder.useTimeout(Duration.ZERO));
        assertInvalid(() -> builder.useTimeout(Duration.ofSeconds(-1)));
        assertInvalid(() -> new CircuitBreaker(0, Duration.ofSeconds(1)));
        assertInvalid(() -> new CircuitBreaker(1, Duration.ZERO));
        assertInvalid(() -> new CircuitBreaker(1, Duration.ofSeconds(-1)));
        assertInvalid(() -> new HandlerRegistry<String, String>().add("", (request, next, token) -> null));
        assertThrows(NullPointerException.class, () -> builder.useMetrics(null));
        assertThrows(NullPointerException.class, () -> builder.useRetry(null));
        assertThrows(NullPointerException.class, () -> builder.useCircuitBreaker(null));
        assertThrows(NullPointerException.class, () -> builder.withUnhandledSink(null));
        assertThrows(NullPointerException.class, () -> builder.useValidation(List.of(), null));
        assertThrows(NullPointerException.class, () -> new CancellationTokenSource(null));
        assertEquals(0, builder.build().count());
    }

    private static void assertInvalid(org.junit.jupiter.api.function.Executable action) {
        assertThrows(IllegalArgumentException.class, action);
    }

    private static <E extends Throwable> E assertFails(Class<E> type, CompletionStage<?> stage) {
        // A dependent stage reports a cancellation like any other failure
        var failure = assertThrows(
                ExecutionException.class,
                () -> stage.thenApply(response -> response).toCompletableFuture().get(20, TimeUnit.SECONDS),
                () -> "Expected " + type.getName());
        return assertInstanceOf(type, failure.getCause());
    }

    private static <R> R join(CompletionStage<R> stage) {
        return stage.toCompletableFuture().join();
    }

    private static <R> CompletableFuture<R> completed(R response) {
        return CompletableFuture.completedFuture(response);
    }

    private static CompletionStage<String> failOrEcho(String request, CancellationToken token) {
        return request.equals("fail") ? CompletableFuture.failedFuture(new BoomException()) : completed(request);
    }

    private static final class BoomException extends RuntimeException {

        private static final long serialVersionUID = 1L;
    }

    private static final class CustomChain implements Chain<Integer, String> {

        @Override
        public int count() {
            return 1;
        }

        @Override
        public CompletionStage<String> execute(Integer request, CancellationToken cancellationToken) {
            return completed("custom");
        }
    }

    private static final class RecordingMetrics implements ChainMetrics {

        private final List<String> entries = new ArrayList<>();

        @Override
        public void recordRequest(String chainName, ChainOutcome outcome, Duration duration) {
            entries.add(chainName + ":" + outcome);
        }

        @Override
        public void recordHandled(String chainName, String handlerName) {
            entries.add(chainName + ":" + handlerName);
        }
    }

    /** Emits every item up to a limit without honouring its cancellation, or fails for a negative one. */
    private static final class IterableSubscription implements Flow.Subscription {

        private final Flow.Subscriber<? super Integer> subscriber;
        private final int limit;
        private boolean cancelled;

        IterableSubscription(Flow.Subscriber<? super Integer> subscriber, int limit) {
            this.subscriber = subscriber;
            this.limit = limit;
        }

        @Override
        public void request(long count) {
            for (var i = 0; i < limit; i++) {
                subscriber.onNext(i);
            }
            if (cancelled) {
                subscriber.onError(new BoomException());
            }
            if (limit < 0) {
                subscriber.onError(new BoomException());
            } else {
                subscriber.onComplete();
            }
        }

        @Override
        public void cancel() {
            cancelled = true;
        }
    }

    private static final class CollectingSubscriber implements Flow.Subscriber<Integer> {

        private final CancellationTokenSource source;
        private final List<Integer> items = new ArrayList<>();
        private final AtomicInteger signals = new AtomicInteger();
        private final CompletableFuture<List<Integer>> result = new CompletableFuture<>();

        /** Cancels {@code source}, when there is one, after the first item. */
        CollectingSubscriber(CancellationTokenSource source) {
            this.source = source;
        }

        @Override
        public void onSubscribe(Flow.Subscription subscription) {
            subscription.request(Long.MAX_VALUE);
        }

        @Override
        public void onNext(Integer item) {
            items.add(item);
            if (source != null) {
                source.cancel();
            }
        }

        @Override
        public void onError(Throwable throwable) {
            signals.incrementAndGet();
            result.completeExceptionally(throwable);
        }

        @Override
        public void onComplete() {
            signals.incrementAndGet();
            result.complete(items);
        }
    }

    /** Discovered through {@code META-INF/services}. */
    @MessageHandler(chain = "orders", order = -1, name = "small")
    public static final class SmallOrderHandler extends HandlerBase<Integer, String> {

        private final String response;

        public SmallOrderHandler() {
            this("small");
        }

        SmallOrderHandler(String response) {
            this.response = response;
        }

        @Override
        protected boolean canHandle(Integer request) {
            return request < 100;
        }

        @Override
        protected CompletionStage<String> process(Integer request, CancellationToken cancellationToken) {
            return completed(response);
        }
    }

    /** Discovered through {@code META-INF/services}. */
    @MessageHandler(chain = "orders", order = 10)
    public static final class LargeOrderHandler implements Handler<Integer, String> {

        @Override
        public CompletionStage<String> handle(
                Integer request, NextHandler<Integer, String> nextHandler, CancellationToken cancellationToken) {
            return completed("large");
        }
    }

    /** Declared as a service but not annotated, therefore ignored. */
    public static final class UndeclaredHandler implements Handler<Integer, String> {

        @Override
        public CompletionStage<String> handle(
                Integer request, NextHandler<Integer, String> nextHandler, CancellationToken cancellationToken) {
            return completed("undeclared");
        }
    }

    @MessageHandler(chain = "dependent")
    record DependentHandler(String dependency) implements Handler<Integer, String> {

        @Override
        public CompletionStage<String> handle(
                Integer request, NextHandler<Integer, String> nextHandler, CancellationToken cancellationToken) {
            return completed(dependency);
        }
    }

    @MessageHandler(chain = "dependent")
    static final class NotAHandler {
    }
}
