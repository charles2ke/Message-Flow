package io.github.messageflow;

/** Thrown by the circuit breaker middleware when it rejects a request. */
public final class CircuitOpenException extends IllegalStateException {

    private static final long serialVersionUID = 1L;

    /** Creates the exception. */
    public CircuitOpenException() {
        super("The circuit is open; the request was not executed.");
    }
}
