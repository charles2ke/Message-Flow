package io.github.messageflow;

import java.util.concurrent.CancellationException;

/** The outcome of a request recorded by {@link ChainMetrics}. */
public enum ChainOutcome {

    /** The chain produced a response. */
    COMPLETED,

    /** No handler accepted the request. */
    UNHANDLED,

    /** The request was cancelled. */
    CANCELLED,

    /** A handler failed. */
    FAILED;

    static ChainOutcome of(Throwable throwable) {
        if (throwable == null) {
            return COMPLETED;
        }

        var failure = Stages.unwrap(throwable);
        if (failure instanceof UnhandledRequestException) {
            return UNHANDLED;
        }
        return failure instanceof CancellationException ? CANCELLED : FAILED;
    }
}
