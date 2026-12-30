package io.github.messageflow;

import java.util.ArrayList;
import java.util.List;
import java.util.Objects;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.CompletionStage;

/**
 * Publishes a notification to every registered handler. Contrary to a chain, every handler receives
 * the message and none of them produces a response.
 *
 * @param <T> the type of the notification
 */
public final class NotificationPublisher<T> {

    private final List<NotificationHandler<T>> handlers;
    private final PublishStrategy strategy;

    /**
     * Creates a publisher.
     *
     * @param handlers the handlers, in invocation order
     * @param strategy how the handlers are invoked
     * @throws NullPointerException any argument, or one of the handlers, is {@code null}
     */
    public NotificationPublisher(List<NotificationHandler<T>> handlers, PublishStrategy strategy) {
        this.handlers = List.copyOf(handlers);
        this.strategy = Objects.requireNonNull(strategy, "strategy");
    }

    /**
     * Creates a publisher using {@link PublishStrategy#SEQUENTIAL}.
     *
     * @param handlers the handlers, in invocation order
     * @throws NullPointerException {@code handlers} or one of them is {@code null}
     */
    public NotificationPublisher(List<NotificationHandler<T>> handlers) {
        this(handlers, PublishStrategy.SEQUENTIAL);
    }

    /**
     * Gets the number of handlers.
     *
     * @return the number of handlers
     */
    public int count() {
        return handlers.size();
    }

    /**
     * Publishes the notification to every handler. Without any handler nothing happens.
     *
     * <p>When handlers fail, the returned stage completes exceptionally with the first failure or with
     * a {@link PublishException}, depending on the strategy. A cancellation takes precedence over the
     * failures of the handlers.
     *
     * @param notification      the notification to publish
     * @param cancellationToken a token used to cancel the operation
     * @return a stage completed once every handler completed
     * @throws NullPointerException {@code cancellationToken} is {@code null}
     */
    public CompletionStage<Void> publish(T notification, CancellationToken cancellationToken) {
        Objects.requireNonNull(cancellationToken, "cancellationToken");

        var start = CompletableFuture.runAsync(cancellationToken::throwIfCancellationRequested, Runnable::run);
        return strategy == PublishStrategy.PARALLEL
                ? start.thenCompose(ignored -> publishParallel(notification, cancellationToken))
                : publishSequential(start, notification, cancellationToken);
    }

    /**
     * Publishes the notification to every handler without cancellation support.
     *
     * @param notification the notification to publish
     * @return a stage completed once every handler completed
     */
    public CompletionStage<Void> publish(T notification) {
        return publish(notification, CancellationToken.none());
    }

    private CompletionStage<Void> publishSequential(
            CompletionStage<Void> start,
            T notification,
            CancellationToken cancellationToken) {
        var failures = new ArrayList<Throwable>();
        var publication = start;

        for (var handler : handlers) {
            publication = publication.thenCompose(ignored -> {
                cancellationToken.throwIfCancellationRequested();
                var stage = Stages.invoke(() -> handler.handle(notification, cancellationToken));

                return stage.exceptionally(failure -> {
                    if (strategy == PublishStrategy.SEQUENTIAL) {
                        cancellationToken.throwIfCancellationRequested();
                        throw new CompletionException(Stages.unwrap(failure));
                    }
                    failures.add(Stages.unwrap(failure));
                    return null;
                });
            });
        }

        return publication.thenAccept(ignored -> throwIfFailed(failures, cancellationToken));
    }

    private CompletionStage<Void> publishParallel(T notification, CancellationToken cancellationToken) {
        var stages = handlers.stream()
                .map(handler -> Stages
                        .invoke(() -> handler.handle(notification, cancellationToken))
                        .handle((ignored, failure) -> failure)
                        .toCompletableFuture())
                .toList();

        return CompletableFuture.allOf(stages.toArray(CompletableFuture[]::new)).thenAccept(ignored ->
                throwIfFailed(
                        stages.stream()
                                .map(CompletableFuture::join)
                                .filter(Objects::nonNull)
                                .map(Stages::unwrap)
                                .toList(),
                        cancellationToken));
    }

    private static void throwIfFailed(List<Throwable> failures, CancellationToken cancellationToken) {
        if (!failures.isEmpty()) {
            cancellationToken.throwIfCancellationRequested();
            throw new PublishException(failures);
        }
    }
}
