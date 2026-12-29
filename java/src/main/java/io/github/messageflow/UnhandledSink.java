package io.github.messageflow;

import java.util.concurrent.CompletionStage;

/**
 * Observes a request no handler accepted, for example to store it in a dead-letter queue.
 *
 * @param <T> the type of the request flowing through the chain
 */
@FunctionalInterface
public interface UnhandledSink<T> {

    /**
     * Observes the request.
     *
     * @param request           the request no handler accepted
     * @param cancellationToken a token used to cancel the operation
     * @return a stage completed once the request was observed
     */
    CompletionStage<Void> observe(T request, CancellationToken cancellationToken);
}
