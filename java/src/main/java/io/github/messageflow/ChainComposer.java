package io.github.messageflow;

import java.util.function.Consumer;

/**
 * Turns the step invoked when no handler accepted the request into an executable pipeline.
 */
@FunctionalInterface
interface ChainComposer<T, R> {

    /**
     * Composes the pipeline.
     *
     * @param terminal the step invoked when no handler accepted the request
     * @param observer receives the name of the handler that produced a response, may be {@code null}
     * @return the executable pipeline
     */
    ChainNextHandler<T, R> compose(ChainNextHandler<T, R> terminal, Consumer<String> observer);
}
