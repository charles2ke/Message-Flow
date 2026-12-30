package io.github.messageflow;

import java.time.Duration;
import java.util.Objects;
import java.util.function.LongSupplier;

/**
 * Stops sending requests to a failing dependency until it had time to recover.
 *
 * <p>The breaker opens after a number of consecutive failures and rejects requests with
 * {@link CircuitOpenException}. Once the break duration elapsed it lets a single request through: the
 * circuit closes when it succeeds and opens again when it fails. Cancellations, unhandled requests and
 * invalid requests are not failures. The breaker holds the state of one dependency, so share the same
 * instance between every chain calling that dependency. It is thread-safe.
 */
public final class CircuitBreaker {

    private final int failureThreshold;
    private final long breakNanoseconds;
    private final LongSupplier nanoClock;

    private CircuitState state = CircuitState.CLOSED;
    private int failures;
    private long openedAt;
    private boolean probing;
    // Incremented on every transition, so that a request which started before a transition cannot
    // change the state the breaker moved to in the meantime.
    private long generation;

    /**
     * Creates a closed circuit breaker.
     *
     * @param failureThreshold the number of consecutive failures that opens the circuit
     * @param breakDuration    how long the circuit stays open
     * @throws NullPointerException     {@code breakDuration} is {@code null}
     * @throws IllegalArgumentException {@code failureThreshold} is less than 1 or
     *                                  {@code breakDuration} is not positive
     */
    public CircuitBreaker(int failureThreshold, Duration breakDuration) {
        this(failureThreshold, breakDuration, System::nanoTime);
    }

    /**
     * Creates a closed circuit breaker measuring time with the given clock.
     *
     * @param failureThreshold the number of consecutive failures that opens the circuit
     * @param breakDuration    how long the circuit stays open
     * @param nanoClock        returns a monotonic time, in nanoseconds
     * @throws NullPointerException     {@code breakDuration} or {@code nanoClock} is {@code null}
     * @throws IllegalArgumentException {@code failureThreshold} is less than 1 or
     *                                  {@code breakDuration} is not positive
     */
    public CircuitBreaker(int failureThreshold, Duration breakDuration, LongSupplier nanoClock) {
        if (failureThreshold < 1) {
            throw new IllegalArgumentException("failureThreshold must be at least 1.");
        }
        if (breakDuration.isNegative() || breakDuration.isZero()) {
            throw new IllegalArgumentException("breakDuration must be positive.");
        }

        this.failureThreshold = failureThreshold;
        this.breakNanoseconds = breakDuration.toNanos();
        this.nanoClock = Objects.requireNonNull(nanoClock, "nanoClock");
    }

    /**
     * Gets the current state of the circuit.
     *
     * @return the state of the circuit
     */
    public synchronized CircuitState state() {
        if (state == CircuitState.OPEN && nanoClock.getAsLong() - openedAt >= breakNanoseconds) {
            transitionTo(CircuitState.HALF_OPEN);
        }
        return state;
    }

    /** Asks to execute a request and returns the permit to report its outcome with. */
    synchronized long enter() {
        var current = state();
        if (current == CircuitState.OPEN || probing) {
            throw new CircuitOpenException();
        }

        probing = current == CircuitState.HALF_OPEN;
        return generation;
    }

    synchronized void succeed(long permit) {
        if (permit != generation) {
            return;
        }

        failures = 0;
        if (probing) {
            transitionTo(CircuitState.CLOSED);
        }
    }

    synchronized void fail(long permit, Throwable failure) {
        if (permit != generation) {
            return;
        }

        if (!RetryOptions.isFailure(failure)) {
            probing = false;
            return;
        }

        failures++;
        if (probing || failures >= failureThreshold) {
            openedAt = nanoClock.getAsLong();
            transitionTo(CircuitState.OPEN);
        }
    }

    private void transitionTo(CircuitState next) {
        state = next;
        failures = 0;
        probing = false;
        generation++;
    }
}
