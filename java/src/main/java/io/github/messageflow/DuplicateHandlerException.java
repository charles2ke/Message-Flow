package io.github.messageflow;

/** Thrown when two handlers are registered under the same name. */
public final class DuplicateHandlerException extends IllegalStateException {

    private static final long serialVersionUID = 1L;

    private final String handlerName;

    /**
     * Creates an exception for the given name.
     *
     * @param handlerName the name that is already registered
     */
    public DuplicateHandlerException(String handlerName) {
        super("A handler named '" + handlerName + "' is already registered.");
        this.handlerName = handlerName;
    }

    /**
     * Gets the name that is already registered.
     *
     * @return the name of the handler
     */
    public String handlerName() {
        return handlerName;
    }
}
