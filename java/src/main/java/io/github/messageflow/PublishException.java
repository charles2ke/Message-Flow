package io.github.messageflow;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/**
 * Aggregates the failures of the handlers of a {@link NotificationPublisher}. Its cause is the first
 * failure.
 */
public final class PublishException extends RuntimeException {

    private static final long serialVersionUID = 1L;

    private final ArrayList<Throwable> failures;

    PublishException(List<Throwable> failures) {
        super(failures.size() + " notification handler(s) failed.", failures.get(0));
        this.failures = new ArrayList<>(failures);
    }

    /**
     * Gets the failures of the handlers, in registration order.
     *
     * @return the failures
     */
    public List<Throwable> failures() {
        return Collections.unmodifiableList(failures);
    }
}
