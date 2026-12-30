package io.github.messageflow;

import java.util.Objects;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Creates {@link CancellationToken} instances and signals their cancellation.
 */
public final class CancellationTokenSource {

    private final AtomicBoolean cancelled = new AtomicBoolean();
    private final CancellationToken token;

    /** Creates an independent source. */
    public CancellationTokenSource() {
        token = new CancellationToken(cancelled, null);
    }

    /**
     * Creates a source whose token is also cancelled when {@code parent} is.
     *
     * @param parent the token to link to
     * @throws NullPointerException {@code parent} is {@code null}
     */
    public CancellationTokenSource(CancellationToken parent) {
        token = new CancellationToken(cancelled, Objects.requireNonNull(parent, "parent"));
    }

    /**
     * Gets the token signalled by this source.
     *
     * @return the token of this source
     */
    public CancellationToken token() {
        return token;
    }

    /** Signals cancellation to every holder of {@link #token()}. */
    public void cancel() {
        cancelled.set(true);
    }
}
