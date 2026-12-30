package io.github.messageflow;

import java.util.Objects;
import java.util.concurrent.CancellationException;
import java.util.concurrent.CompletionStage;
import java.util.concurrent.Flow;

/** Executes chains whose response is a stream of items. */
public final class ChainStreams {

    private ChainStreams() {
    }

    /**
     * Sends a request through a chain that responds with a stream, and stops the stream when the token
     * is cancelled.
     *
     * <p>The token is checked for every item: once it is cancelled the subscription is cancelled and
     * the subscriber fails with a {@link CancellationException}. The middlewares of the chain cover the
     * creation of the stream, not its consumption.
     *
     * @param <T>               the type of the request flowing through the chain
     * @param <I>               the type of the items
     * @param chain             the chain to execute
     * @param request           the request to process
     * @param cancellationToken a token used to cancel the operation
     * @return the stream produced by the first handler that accepted the request
     * @throws NullPointerException {@code chain} or {@code cancellationToken} is {@code null}
     */
    public static <T, I> CompletionStage<Flow.Publisher<I>> stream(
            Chain<T, Flow.Publisher<I>> chain,
            T request,
            CancellationToken cancellationToken) {
        Objects.requireNonNull(chain, "chain");

        return chain.execute(request, cancellationToken).thenApply(publisher ->
                subscriber -> publisher.subscribe(new CancellableSubscriber<>(
                        Objects.requireNonNull(subscriber, "subscriber"), cancellationToken)));
    }

    private static final class CancellableSubscriber<I> implements Flow.Subscriber<I> {

        private final Flow.Subscriber<? super I> subscriber;
        private final CancellationToken cancellationToken;
        private Flow.Subscription subscription;
        private boolean cancelled;

        CancellableSubscriber(Flow.Subscriber<? super I> subscriber, CancellationToken cancellationToken) {
            this.subscriber = subscriber;
            this.cancellationToken = cancellationToken;
        }

        @Override
        public void onSubscribe(Flow.Subscription subscription) {
            this.subscription = subscription;
            boolean alreadyCancelled = cancellationToken.isCancellationRequested();
            if (alreadyCancelled) {
                cancelled = true;
                subscription.cancel();
            }
            subscriber.onSubscribe(subscription);
            if (alreadyCancelled) {
                subscriber.onError(new CancellationException("The operation was cancelled."));
            }
        }

        @Override
        public void onNext(I item) {
            // Items can still arrive after the subscription was cancelled
            if (cancelled) {
                return;
            }

            if (cancellationToken.isCancellationRequested()) {
                cancelled = true;
                subscription.cancel();
                subscriber.onError(new CancellationException("The operation was cancelled."));
            } else {
                subscriber.onNext(item);
            }
        }

        @Override
        public void onError(Throwable throwable) {
            if (!cancelled) {
                subscriber.onError(throwable);
            }
        }

        @Override
        public void onComplete() {
            if (cancelled) {
                return;
            }

            if (cancellationToken.isCancellationRequested()) {
                cancelled = true;
                subscription.cancel();
                subscriber.onError(new CancellationException("The operation was cancelled."));
            } else {
                subscriber.onComplete();
            }
        }
    }
}
