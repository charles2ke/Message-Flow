package io.github.messageflow;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import java.io.IOException;
import java.nio.file.Path;
import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionException;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Predicate;
import java.util.stream.Stream;
import java.util.stream.StreamSupport;
import org.junit.jupiter.api.DynamicTest;
import org.junit.jupiter.api.TestFactory;

/** Runs the scenarios shared by every port of the library. */
class ConformanceTest {

    private static final JsonNode DOCUMENT = read();

    @TestFactory
    Stream<DynamicTest> chains() {
        return elements(DOCUMENT.get("scenarios")).map(scenario -> DynamicTest.dynamicTest(
                scenario.get("name").asText(), () -> runChain(scenario)));
    }

    @TestFactory
    Stream<DynamicTest> notifications() {
        return elements(DOCUMENT.get("notifications")).map(scenario -> DynamicTest.dynamicTest(
                scenario.get("name").asText(), () -> runNotification(scenario)));
    }

    @TestFactory
    Stream<DynamicTest> retryDelays() {
        return elements(DOCUMENT.get("retryDelays")).map(scenario -> DynamicTest.dynamicTest(
                scenario.toString(), () -> runRetryDelays(scenario)));
    }

    private static void runChain(JsonNode scenario) throws IOException {
        var log = new Log();
        var builder = Chain.<String, String>create();
        configure(builder, scenario.get("chain"), log);
        var chain = builder.build();

        for (var request : scenario.get("requests")) {
            log.clear();
            String response = null;
            Throwable failure = null;
            try {
                response = chain.execute(request.get("input").asText()).toCompletableFuture().join();
            } catch (CompletionException exception) {
                failure = exception.getCause();
            }

            assertEquals(text(request, "error"), errorName(failure));
            assertEquals(text(request, "response"), response);
            assertLog(request.get("trace"), log.trace);
            assertLog(request.get("unhandled"), log.unhandled);
            assertLog(request.get("metrics"), log.metrics);
            if (request.has("errors")) {
                var expected = elements(request.get("errors"))
                        .map(error -> new ValidationError(
                                error.get("field").asText(), error.get("message").asText()))
                        .toList();
                assertEquals(expected, ((RequestValidationException) failure).errors());
            }
        }

        if (scenario.has("composition")) {
            assertEquals(scenario.get("composition"), new ObjectMapper().readTree(chain.describe().toJson()));
        }
        if (scenario.has("mermaid")) {
            assertEquals(scenario.get("mermaid").asText(), chain.describe().toMermaid());
        }
    }

    private static void runNotification(JsonNode scenario) {
        var trace = new ArrayList<String>();
        var handlers = elements(scenario.get("handlers"))
                .<NotificationHandler<String>>map(handler -> (notification, token) -> {
                    var name = handler.get("name").asText();
                    trace.add(name);
                    return handler.path("fails").asBoolean()
                            ? CompletableFuture.failedFuture(new IllegalStateException(name))
                            : CompletableFuture.completedFuture(null);
                })
                .toList();
        var strategy = PublishStrategy.valueOf(
                scenario.get("strategy").asText().replaceAll("([A-Z])", "_$1").toUpperCase(Locale.ROOT));
        var publisher = new NotificationPublisher<>(handlers, strategy);

        List<Throwable> failures = List.of();
        try {
            publisher.publish("message").toCompletableFuture().join();
        } catch (CompletionException exception) {
            failures = exception.getCause() instanceof PublishException publishException
                    ? publishException.failures()
                    : List.of(exception.getCause());
        }

        assertLog(scenario.get("failures"), failures.stream().map(Throwable::getMessage).toList());
        assertLog(scenario.get("trace"), trace);
        assertEquals(handlers.size(), publisher.count());
    }

    private static void runRetryDelays(JsonNode scenario) {
        var defaults = RetryOptions.defaults();
        var options = new RetryOptions(
                defaults.maxAttempts(),
                Duration.ofMillis(scenario.path("baseDelay").asLong(defaults.baseDelay().toMillis())),
                Duration.ofMillis(scenario.path("maxDelay").asLong(defaults.maxDelay().toMillis())),
                scenario.path("backoffFactor").asDouble(defaults.backoffFactor()),
                scenario.path("jitter").asDouble(defaults.jitter()),
                defaults.shouldRetry(),
                () -> scenario.path("random").asDouble());

        var attempt = 0;
        for (var delay : scenario.get("delays")) {
            attempt++;
            assertEquals(delay.asDouble(), options.getDelay(attempt).toNanos() / 1_000_000d, 0.001);
        }
    }

    private static void configure(ChainBuilder<String, String> builder, JsonNode chain, Log log) {
        for (var step : chain.get("steps")) {
            addStep(builder, step, log);
        }

        if (chain.has("unhandledSink")) {
            builder.withUnhandledSink((request, token) -> {
                log.unhandled.add(request);
                return CompletableFuture.completedFuture(null);
            });
        }
        if (chain.has("fallback")) {
            var fallback = chain.get("fallback").asText();
            builder.withFallback((request, token) -> CompletableFuture.completedFuture(fallback));
        }
    }

    private static void addStep(ChainBuilder<String, String> builder, JsonNode step, Log log) {
        var name = text(step, "name");

        switch (step.get("type").asText()) {
            case "handler" -> builder.use(name, plainHandler(step, log));
            case "when" -> builder.useWhen(name, accepts(step, "accepts"), (request, token) -> {
                log.trace.add(name);
                return CompletableFuture.completedFuture(step.get("response").asText());
            });
            case "middleware" -> builder.use(name, (request, next, token) -> {
                log.trace.add(name);
                return next.handle(request, token).thenApply(step.get("prefix").asText()::concat);
            });
            case "branch" -> builder.useBranch(
                    name, accepts(step, "accepts"), branch -> configure(branch, step.get("chain"), log));
            case "merge" -> {
                var merged = Chain.<String, String>create();
                configure(merged, step.get("chain"), log);
                builder.use(merged.build());
            }
            case "flaky" -> {
                var failures = new AtomicInteger(step.get("failures").asInt());
                builder.use(name, (request, next, token) -> {
                    log.trace.add(name);
                    return failures.getAndDecrement() > 0
                            ? CompletableFuture.failedFuture(new IllegalStateException(name))
                            : CompletableFuture.completedFuture(step.get("response").asText());
                });
            }
            case "hang" -> builder.use(name, (request, next, token) -> {
                log.trace.add(name);
                return new CompletableFuture<>();
            });
            case "validation" -> {
                var validators = elements(step.get("rules")).map(ConformanceTest::validator).toList();
                if (step.has("onInvalid")) {
                    builder.useValidation(validators, (request, errors) -> step.get("onInvalid").asText());
                } else {
                    builder.useValidation(validators);
                }
            }
            case "retry" -> builder.useRetry(RetryOptions.defaults()
                    .withMaxAttempts(step.get("maxAttempts").asInt())
                    .withBackoff(Duration.ZERO, Duration.ZERO, 1));
            case "timeout" -> builder.useTimeout(Duration.ofMillis(step.get("milliseconds").asLong()));
            case "circuitBreaker" -> builder.useCircuitBreaker(
                    new CircuitBreaker(step.get("failureThreshold").asInt(), Duration.ofHours(1)));
            case "metrics" -> builder.useMetrics(log, name);
            case "registry" -> {
                var registry = new HandlerRegistry<String, String>();
                for (var handler : step.get("handlers")) {
                    var handlerName = handler.get("name").asText();
                    var order = handler.path("order").asInt();
                    if (handler.has("when")) {
                        registry.add(handlerName, plainHandler(handler, log), order, accepts(handler, "when"));
                    } else {
                        registry.add(handlerName, plainHandler(handler, log), order);
                    }
                }
                registry.applyTo(builder);
            }
            default -> throw new IllegalArgumentException("Unknown step: " + step);
        }
    }

    private static Handler<String, String> plainHandler(JsonNode step, Log log) {
        var accepts = accepts(step, "accepts");
        return (request, next, token) -> {
            log.trace.add(step.get("name").asText());
            return accepts.test(request)
                    ? CompletableFuture.completedFuture(step.get("response").asText())
                    : next.handle(request, token);
        };
    }

    private static Validator<String> validator(JsonNode rule) {
        return (request, token) -> CompletableFuture.completedFuture(
                request.contains(rule.get("forbids").asText())
                        ? List.of(new ValidationError(rule.get("field").asText(), rule.get("message").asText()))
                        : List.of());
    }

    private static Predicate<String> accepts(JsonNode step, String property) {
        var prefix = step.get(property).asText();
        return request -> request.startsWith(prefix);
    }

    private static String errorName(Throwable failure) {
        if (failure == null) {
            return null;
        }
        if (failure instanceof UnhandledRequestException) {
            return "unhandled";
        }
        if (failure instanceof RequestValidationException) {
            return "validation";
        }
        if (failure instanceof ChainTimeoutException) {
            return "timeout";
        }
        return failure instanceof CircuitOpenException ? "circuitOpen" : "failure";
    }

    private static void assertLog(JsonNode expected, List<String> actual) {
        if (expected != null) {
            assertEquals(elements(expected).map(JsonNode::asText).toList(), actual);
        }
    }

    private static String text(JsonNode node, String property) {
        return node.has(property) ? node.get(property).asText() : null;
    }

    private static Stream<JsonNode> elements(JsonNode array) {
        return StreamSupport.stream(array.spliterator(), false);
    }

    private static JsonNode read() {
        try {
            return new ObjectMapper().readTree(Path.of("..", "conformance", "scenarios.json").toFile());
        } catch (IOException exception) {
            throw new IllegalStateException(exception);
        }
    }

    private static final class Log implements ChainMetrics {

        private final List<String> trace = new ArrayList<>();
        private final List<String> unhandled = new ArrayList<>();
        private final List<String> metrics = new ArrayList<>();

        void clear() {
            trace.clear();
            unhandled.clear();
            metrics.clear();
        }

        @Override
        public void recordRequest(String chainName, ChainOutcome outcome, Duration duration) {
            assertFalse(duration.isNegative());
            metrics.add(chainName + ":request:" + outcome.name().toLowerCase(Locale.ROOT));
        }

        @Override
        public void recordHandled(String chainName, String handlerName) {
            metrics.add(chainName + ":handled:" + handlerName);
        }
    }
}
