package io.github.messageflow;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotEquals;
import static org.junit.jupiter.api.Assertions.assertSame;

import java.util.Arrays;
import java.util.UUID;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionStage;
import org.junit.jupiter.api.Test;
import org.springframework.context.ApplicationContext;
import org.springframework.context.annotation.AnnotationConfigApplicationContext;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.context.annotation.Import;
import org.springframework.context.annotation.Scope;

/** Verifies the Spring recipe documented in the README. */
class SpringRecipeTest {

    @Test
    void resolvesHandlersFromTheContextInTheirOwnScope() {
        try (var context = new AnnotationConfigApplicationContext(ChainConfiguration.class)) {
            var chain = context.getBean(TextChain.class).chain();
            var other = context.getBean(TextChain.class).chain();

            var greeting = chain.execute("hello").toCompletableFuture().join();
            assertEquals(greeting, chain.execute("hello").toCompletableFuture().join());
            assertNotEquals(greeting, other.execute("hello").toCompletableFuture().join());

            assertSame(
                    chain.execute("clock").toCompletableFuture().join(),
                    other.execute("clock").toCompletableFuture().join());
        }
    }

    record TextChain(Chain<String, Object> chain) {
    }

    @Configuration
    @Import({GreetingHandler.class, ClockHandler.class, RequestId.class})
    static class ChainConfiguration {

        @Bean
        HandlerRegistry<String, Object> textHandlers(ApplicationContext context) {
            var types = Arrays.stream(context.getBeanNamesForAnnotation(MessageHandler.class))
                    .<Class<?>>map(context::getType)
                    .toList();
            return new HandlerRegistry<String, Object>().addTypes(types, "text");
        }

        @Bean
        @Scope("prototype")
        TextChain textChain(HandlerRegistry<String, Object> textHandlers, ApplicationContext context) {
            return new TextChain(textHandlers.applyTo(Chain.create(), context::getBean).build());
        }
    }

    @Scope("prototype")
    static class RequestId {

        private final UUID value = UUID.randomUUID();
    }

    @Scope("prototype")
    @MessageHandler(chain = "text", order = 1)
    static class GreetingHandler extends HandlerBase<String, Object> {

        private final RequestId requestId;

        GreetingHandler(RequestId requestId) {
            this.requestId = requestId;
        }

        @Override
        protected boolean canHandle(String request) {
            return request.equals("hello");
        }

        @Override
        protected CompletionStage<Object> process(String request, CancellationToken cancellationToken) {
            return CompletableFuture.completedFuture(requestId.value);
        }
    }

    @MessageHandler(chain = "text", order = 2)
    static class ClockHandler extends HandlerBase<String, Object> {

        @Override
        protected boolean canHandle(String request) {
            return request.equals("clock");
        }

        @Override
        protected CompletionStage<Object> process(String request, CancellationToken cancellationToken) {
            return CompletableFuture.completedFuture(this);
        }
    }
}
