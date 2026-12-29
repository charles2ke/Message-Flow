package io.github.messageflow;

/**
 * Creates or looks up the instance of a handler class, typically with the lookup method of a
 * dependency injection container such as {@code applicationContext::getBean}.
 */
@FunctionalInterface
public interface HandlerResolver {

    /**
     * Resolves an instance.
     *
     * @param <H>  the type of the handler
     * @param type the class of the handler
     * @return the instance
     */
    <H> H resolve(Class<H> type);
}
