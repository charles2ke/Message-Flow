package io.github.messageflow;

/** How a {@link NotificationPublisher} invokes its handlers. */
public enum PublishStrategy {

    /** One after the other; the first failure stops the publication and is reported unchanged. */
    SEQUENTIAL,

    /** One after the other; every handler runs and the failures are aggregated. */
    SEQUENTIAL_CONTINUE_ON_ERROR,

    /**
     * All at once; every handler runs and the failures are aggregated. The handlers start on the
     * calling thread, so one that blocks instead of returning its stage delays the others.
     */
    PARALLEL
}
