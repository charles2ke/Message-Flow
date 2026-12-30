package io.github.messageflow;

import java.util.Optional;

/**
 * Describes a handler of a {@link HandlerRegistry}.
 *
 * @param name        the unique name of the handler
 * @param order       the position of the handler; lower values run first
 * @param handlerType the class to resolve, or empty for a supplied instance
 */
public record HandlerRegistration(String name, int order, Optional<Class<?>> handlerType) {
}
