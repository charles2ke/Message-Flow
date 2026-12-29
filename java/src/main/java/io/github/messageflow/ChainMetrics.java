package io.github.messageflow;

import java.time.Duration;

/**
 * Receives the measurements of the metrics middleware.
 *
 * <p>The interface is intentionally minimal so the library stays dependency-free: an adapter over a
 * Micrometer registry or an OpenTelemetry meter is a few lines of code. Implementations must be
 * thread-safe.
 */
public interface ChainMetrics {

    /**
     * Records an executed request.
     *
     * @param chainName the name identifying the chain
     * @param outcome   the outcome of the request
     * @param duration  the duration of the request
     */
    void recordRequest(String chainName, ChainOutcome outcome, Duration duration);

    /**
     * Records which handler produced a response.
     *
     * @param chainName   the name identifying the chain
     * @param handlerName the name of the handler, or {@code fallback}
     */
    void recordHandled(String chainName, String handlerName);
}
