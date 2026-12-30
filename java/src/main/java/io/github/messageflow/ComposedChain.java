package io.github.messageflow;

import java.util.Objects;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionStage;

/**
 * Default {@link Chain} implementation. The handler pipeline is composed once, at build time, so
 * execution is a simple delegate call.
 *
 * @param <T> the type of the request flowing through the chain
 * @param <R> the type of the response produced by the chain
 */
public final class ComposedChain<T, R> implements Chain<T, R> {

    private final ChainComposer<T, R> composer;
    private final ChainNextHandler<T, R> pipeline;
    private final int count;
    private final ChainNode description;

    ComposedChain(
            ChainComposer<T, R> composer,
            int count,
            ChainNode description,
            UnhandledSink<T> unhandledSink) {
        this.composer = composer;
        this.count = count;
        this.description = description;
        this.pipeline = composer.compose(
                unhandledSink == null
                        ? (request, cancellationToken, additionalObserver) -> unhandled(request, cancellationToken)
                        : (request, cancellationToken, additionalObserver) -> unhandledSink
                                .observe(request, cancellationToken)
                                .thenCompose(ignored -> unhandled(request, cancellationToken)),
                null);
    }

    /**
     * Gets the open composition of the chain: it turns the step invoked when no handler of this chain
     * accepted the request into the executable pipeline. It allows the chain to be merged into another
     * chain without re-running its builder.
     *
     * @return the open composition of the chain
     */
    ChainComposer<T, R> composer() {
        return composer;
    }

    @Override
    public ChainNode describe() {
        return description;
    }

    @Override
    public int count() {
        return count;
    }

    @Override
    public CompletionStage<R> execute(T request, CancellationToken cancellationToken) {
        Objects.requireNonNull(cancellationToken, "cancellationToken");
        return pipeline.handle(request, cancellationToken, null);
    }

    private static <T, R> CompletionStage<R> unhandled(T request, CancellationToken cancellationToken) {
        return CompletableFuture.failedFuture(new UnhandledRequestException());
    }
}
