package io.github.messageflow;

import java.util.Collection;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Optional;
import java.util.ServiceLoader;
import java.util.function.Function;
import java.util.function.Predicate;
import java.util.stream.Stream;

/**
 * Collects handlers contributed by independent modules and adds them to a chain in a stable order.
 *
 * <p>Handlers are sorted by order and then by name, so the composition depends neither on the
 * registration order nor on the order in which classes are discovered. Names are unique.
 *
 * @param <T> the type of the request flowing through the chain
 * @param <R> the type of the response produced by the chain
 */
public final class HandlerRegistry<T, R> {

    private final Map<String, Entry<T, R>> entries = new HashMap<>();

    /** Creates an empty registry. */
    public HandlerRegistry() {
    }

    /**
     * Gets the registered handlers, in the order they are added to a chain.
     *
     * @return the registered handlers
     */
    public List<HandlerRegistration> registrations() {
        return sorted().map(Entry::registration).toList();
    }

    /**
     * Registers a handler at position 0.
     *
     * @param name    the unique name of the handler
     * @param handler the handler
     * @return the same registry instance, for chaining
     * @throws DuplicateHandlerException the name is already registered
     */
    public HandlerRegistry<T, R> add(String name, Handler<T, R> handler) {
        return add(name, handler, 0);
    }

    /**
     * Registers a handler.
     *
     * @param name    the unique name of the handler
     * @param handler the handler
     * @param order   the position of the handler; lower values run first
     * @return the same registry instance, for chaining
     * @throws DuplicateHandlerException the name is already registered
     */
    public HandlerRegistry<T, R> add(String name, Handler<T, R> handler, int order) {
        Objects.requireNonNull(handler, "handler");
        return add(name, order, Optional.empty(), resolver -> handler, null);
    }

    /**
     * Registers a handler restricted to matching requests; the others skip it.
     *
     * @param name    the unique name of the handler
     * @param handler the handler
     * @param order   the position of the handler; lower values run first
     * @param when    decides whether the request reaches the handler
     * @return the same registry instance, for chaining
     * @throws DuplicateHandlerException the name is already registered
     */
    public HandlerRegistry<T, R> add(String name, Handler<T, R> handler, int order, Predicate<T> when) {
        Objects.requireNonNull(handler, "handler");
        Objects.requireNonNull(when, "when");
        return add(name, order, Optional.empty(), resolver -> handler, when);
    }

    /**
     * Registers the classes annotated with {@link MessageHandler} for the given chain, ignoring the
     * others. The instances are resolved by {@link #applyTo(ChainBuilder, HandlerResolver)}.
     *
     * <p>Use it with the classes found by the classpath scanning of a dependency injection container.
     * The request and response types of a class are erased at run time, so the annotated chain name
     * must identify handlers of the types of this registry.
     *
     * @param types the candidate classes
     * @param chain the chain whose handlers are registered
     * @return the same registry instance, for chaining
     * @throws ClassCastException        an annotated class does not implement {@link Handler}
     * @throws DuplicateHandlerException a name is already registered
     */
    public HandlerRegistry<T, R> addTypes(Collection<? extends Class<?>> types, String chain) {
        Objects.requireNonNull(chain, "chain");

        for (var type : types) {
            var declaration = type.getAnnotation(MessageHandler.class);
            if (declaration != null && declaration.chain().equals(chain)) {
                @SuppressWarnings("unchecked")
                var handlerType = (Class<? extends Handler<T, R>>) type.asSubclass(Handler.class);

                add(
                        declaration.name().isEmpty() ? type.getName() : declaration.name(),
                        declaration.order(),
                        Optional.of(type),
                        resolver -> resolver.resolve(handlerType),
                        null);
            }
        }
        return this;
    }

    /**
     * Discovers the {@link MessageHandler} classes declared as services, and registers those of the
     * given chain.
     *
     * <p>Every module lists its handlers in {@code META-INF/services/io.github.messageflow.Handler}.
     * {@link ServiceLoader} requires a public constructor without parameters; use
     * {@link #addTypes(Collection, String)} for classes with dependencies.
     *
     * @param classLoader the class loader to search
     * @param chain       the chain whose handlers are registered
     * @return the same registry instance, for chaining
     * @throws java.util.ServiceConfigurationError a declared service cannot be loaded
     * @throws DuplicateHandlerException           a name is already registered
     */
    public HandlerRegistry<T, R> scan(ClassLoader classLoader, String chain) {
        var types = ServiceLoader.load(Handler.class, classLoader).stream()
                .map(ServiceLoader.Provider::type)
                .toList();
        return addTypes(types, chain);
    }

    /**
     * Appends the registered handlers to a builder, creating the instances of the registered classes
     * with their public constructor without parameters.
     *
     * @param builder the builder to append the handlers to
     * @return the builder, for chaining
     * @throws IllegalStateException a class cannot be instantiated
     */
    public ChainBuilder<T, R> applyTo(ChainBuilder<T, R> builder) {
        return applyTo(builder, HandlerRegistry::instantiate);
    }

    /**
     * Appends the registered handlers to a builder.
     *
     * @param builder  the builder to append the handlers to
     * @param resolver returns the instances of the registered classes
     * @return the builder, for chaining
     */
    public ChainBuilder<T, R> applyTo(ChainBuilder<T, R> builder, HandlerResolver resolver) {
        Objects.requireNonNull(builder, "builder");
        Objects.requireNonNull(resolver, "resolver");

        sorted().forEach(entry -> {
            var name = entry.registration().name();
            var handler = entry.factory().apply(resolver);

            if (entry.when() == null) {
                builder.use(name, handler);
            } else {
                builder.useBranch(name, entry.when(), branch -> branch.use(name, handler));
            }
        });
        return builder;
    }

    private HandlerRegistry<T, R> add(
            String name,
            int order,
            Optional<Class<?>> handlerType,
            Function<HandlerResolver, Handler<T, R>> factory,
            Predicate<T> when) {
        if (name.isEmpty()) {
            throw new IllegalArgumentException("name must not be empty.");
        }

        var entry = new Entry<>(new HandlerRegistration(name, order, handlerType), factory, when);
        if (entries.putIfAbsent(name, entry) != null) {
            throw new DuplicateHandlerException(name);
        }
        return this;
    }

    private Stream<Entry<T, R>> sorted() {
        return entries.values().stream().sorted(Comparator
                .comparingInt((Entry<T, R> entry) -> entry.registration().order())
                .thenComparing(entry -> entry.registration().name()));
    }

    private static <H> H instantiate(Class<H> type) {
        try {
            return type.getConstructor().newInstance();
        } catch (ReflectiveOperationException exception) {
            throw new IllegalStateException(
                    type.getName() + " could not be created with a public constructor without parameters.",
                    exception);
        }
    }

    private record Entry<T, R>(
            HandlerRegistration registration,
            Function<HandlerResolver, Handler<T, R>> factory,
            Predicate<T> when) {
    }
}
