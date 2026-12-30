package io.github.messageflow;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/** Thrown by the validation middleware when a request is invalid. */
public final class RequestValidationException extends IllegalArgumentException {

    private static final long serialVersionUID = 1L;

    private final ArrayList<ValidationError> errors;

    /**
     * Creates an exception carrying the validation errors.
     *
     * @param errors the errors reported by the validators
     */
    public RequestValidationException(List<ValidationError> errors) {
        super("The request failed validation with " + errors.size() + " error(s).");
        this.errors = new ArrayList<>(errors);
    }

    /**
     * Gets the errors reported by every validator, in registration order.
     *
     * @return the validation errors
     */
    public List<ValidationError> errors() {
        return Collections.unmodifiableList(errors);
    }
}
