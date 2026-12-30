package io.github.messageflow;

import java.util.List;
import java.util.concurrent.CompletionStage;

/**
 * Validates a request before the remainder of a chain handles it.
 *
 * @param <T> the type of the request flowing through the chain
 */
@FunctionalInterface
public interface Validator<T> {

    /**
     * Validates the request.
     *
     * @param request           the request to validate
     * @param cancellationToken a token used to cancel the operation
     * @return the errors of the request, or an empty list when it is valid
     */
    CompletionStage<List<ValidationError>> validate(T request, CancellationToken cancellationToken);
}
