package io.github.messageflow;

import java.util.concurrent.CompletionStage;

/**
 * Reacts to a notification.
 *
 * @param <T> the type of the notification
 */
@FunctionalInterface
public interface NotificationHandler<T> {

    /**
     * Reacts to the notification.
     *
     * @param notification      the published notification
     * @param cancellationToken a token used to cancel the operation
     * @return a stage completed once the notification was handled
     */
    CompletionStage<Void> handle(T notification, CancellationToken cancellationToken);
}
