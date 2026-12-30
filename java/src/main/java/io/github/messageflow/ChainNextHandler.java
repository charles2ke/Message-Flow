package io.github.messageflow;

import java.util.concurrent.CompletionStage;
import java.util.function.Consumer;

@FunctionalInterface
interface ChainNextHandler<T, R> {
    CompletionStage<R> handle(
            T request,
            CancellationToken cancellationToken,
            Consumer<String> additionalObserver);
}
