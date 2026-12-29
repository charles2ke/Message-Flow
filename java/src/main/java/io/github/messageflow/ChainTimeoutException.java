package io.github.messageflow;

import java.time.Duration;

/** Thrown by the timeout middleware when the remainder of the chain takes too long. */
public final class ChainTimeoutException extends RuntimeException {

    private static final long serialVersionUID = 1L;

    private final Duration timeout;

    /**
     * Creates an exception for the given timeout.
     *
     * @param timeout the timeout that elapsed
     */
    public ChainTimeoutException(Duration timeout) {
        super("The chain did not complete within the configured timeout.");
        this.timeout = timeout;
    }

    /**
     * Gets the timeout that elapsed.
     *
     * @return the timeout
     */
    public Duration timeout() {
        return timeout;
    }
}
