package io.github.messageflow;

import java.time.Duration;
import java.util.Objects;
import java.util.concurrent.CancellationException;
import java.util.concurrent.ThreadLocalRandom;
import java.util.function.DoubleSupplier;
import java.util.function.Predicate;

/**
 * Configures the retry middleware. Start from {@link #defaults()} and change what you need.
 *
 * @param maxAttempts   the maximum number of attempts, including the first one; 3 by default
 * @param baseDelay     the delay before the first retry; 200 milliseconds by default
 * @param maxDelay      the upper bound of the delay between two attempts; 30 seconds by default
 * @param backoffFactor the factor the delay is multiplied by after every attempt; 2 by default
 * @param jitter        the fraction of the delay that is randomised, between 0 (none) and 1 (all);
 *                      0.5 by default
 * @param shouldRetry   decides whether a failure is retried; by default every failure is, except
 *                      cancellations, unhandled requests, invalid requests and requests rejected by a
 *                      circuit breaker
 * @param random        the source of the jitter, returning a value between 0 and 1
 */
public record RetryOptions(
        int maxAttempts,
        Duration baseDelay,
        Duration maxDelay,
        double backoffFactor,
        double jitter,
        Predicate<Throwable> shouldRetry,
        DoubleSupplier random) {

    private static final RetryOptions DEFAULTS = new RetryOptions(
            3,
            Duration.ofMillis(200),
            Duration.ofSeconds(30),
            2,
            0.5,
            RetryOptions::isFailure,
            () -> ThreadLocalRandom.current().nextDouble());

    /**
     * Creates the options.
     *
     * @param maxAttempts   the maximum number of attempts, including the first one; 3 by default
     * @param baseDelay     the delay before the first retry; 200 milliseconds by default
     * @param maxDelay      the upper bound of the delay between two attempts; 30 seconds by default
     * @param backoffFactor the factor the delay is multiplied by after every attempt; 2 by default
     * @param jitter        the fraction of the delay that is randomised, between 0 (none) and 1 (all);
     *                      0.5 by default
     * @param shouldRetry   decides whether a failure is retried; by default every failure is, except
     *                      cancellations, unhandled requests, invalid requests and requests rejected by a
     *                      circuit breaker
     * @param random        the source of the jitter, returning a value between 0 and 1
     * @throws NullPointerException     an argument is {@code null}
     * @throws IllegalArgumentException an option is out of range
     */
    public RetryOptions {
        Objects.requireNonNull(shouldRetry, "shouldRetry");
        Objects.requireNonNull(random, "random");
        if (maxAttempts < 1) {
            throw new IllegalArgumentException("maxAttempts must be at least 1.");
        }
        if (baseDelay.isNegative() || maxDelay.isNegative()) {
            throw new IllegalArgumentException("The delays must not be negative.");
        }
        if (!(backoffFactor >= 1)) {
            throw new IllegalArgumentException("backoffFactor must be at least 1.");
        }
        if (!(jitter >= 0 && jitter <= 1)) {
            throw new IllegalArgumentException("jitter must be between 0 and 1.");
        }
    }

    /**
     * Gets the default options.
     *
     * @return the default options
     */
    public static RetryOptions defaults() {
        return DEFAULTS;
    }

    /**
     * Copies the options with another {@link #maxAttempts()}.
     *
     * @param maxAttempts the maximum number of attempts, including the first one
     * @return the modified copy
     */
    public RetryOptions withMaxAttempts(int maxAttempts) {
        return new RetryOptions(maxAttempts, baseDelay, maxDelay, backoffFactor, jitter, shouldRetry, random);
    }

    /**
     * Copies the options with other delays.
     *
     * @param baseDelay     the delay before the first retry
     * @param maxDelay      the upper bound of the delay between two attempts
     * @param backoffFactor the factor the delay is multiplied by after every attempt
     * @return the modified copy
     */
    public RetryOptions withBackoff(Duration baseDelay, Duration maxDelay, double backoffFactor) {
        return new RetryOptions(maxAttempts, baseDelay, maxDelay, backoffFactor, jitter, shouldRetry, random);
    }

    /**
     * Copies the options with another {@link #jitter()}.
     *
     * @param jitter the fraction of the delay that is randomised, between 0 (none) and 1 (all)
     * @return the modified copy
     */
    public RetryOptions withJitter(double jitter) {
        return new RetryOptions(maxAttempts, baseDelay, maxDelay, backoffFactor, jitter, shouldRetry, random);
    }

    /**
     * Copies the options with another {@link #shouldRetry()}.
     *
     * @param shouldRetry decides whether a failure is retried
     * @return the modified copy
     */
    public RetryOptions withShouldRetry(Predicate<Throwable> shouldRetry) {
        return new RetryOptions(maxAttempts, baseDelay, maxDelay, backoffFactor, jitter, shouldRetry, random);
    }

    /**
     * Computes the delay that follows a failed attempt.
     *
     * @param attempt the number of the failed attempt, starting at 1
     * @return the delay before the next attempt
     * @throws IllegalArgumentException {@code attempt} is less than 1
     */
    public Duration getDelay(int attempt) {
        if (attempt < 1) {
            throw new IllegalArgumentException("attempt must be at least 1.");
        }
        if (baseDelay.isZero()) {
            return Duration.ZERO;
        }

        var delay = Math.min(baseDelay.toNanos() * Math.pow(backoffFactor, attempt - 1), maxDelay.toNanos());
        return Duration.ofNanos((long) (delay * (1 - jitter * random.getAsDouble())));
    }

    /**
     * Tells the failure of a dependency apart from the outcomes a resilience policy must not react to.
     */
    static boolean isFailure(Throwable failure) {
        return !(failure instanceof CancellationException
                || failure instanceof UnhandledRequestException
                || failure instanceof RequestValidationException
                || failure instanceof CircuitOpenException);
    }
}
