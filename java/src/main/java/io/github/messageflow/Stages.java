package io.github.messageflow;

import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.CompletionStage;
import java.util.function.Supplier;

/** Helpers shared by the middlewares. */
final class Stages {

    private Stages() {
    }

    /** Invokes an asynchronous step, turning what it throws into a failed stage. */
    static <R> CompletionStage<R> invoke(Supplier<CompletionStage<R>> step) {
        try {
            return step.get();
        } catch (Throwable throwable) {
            return CompletableFuture.failedFuture(throwable);
        }
    }

    /** Gets the original failure of a stage, which dependent stages wrap. */
    static Throwable unwrap(Throwable throwable) {
        return throwable instanceof CompletionException && throwable.getCause() != null
                ? throwable.getCause()
                : throwable;
    }
}
