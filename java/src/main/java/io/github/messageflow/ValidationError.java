package io.github.messageflow;

import java.io.Serializable;
import java.util.Objects;

/**
 * A reason why a request is invalid.
 *
 * @param field   the invalid field, or an empty string when the error concerns the whole request
 * @param message the message describing the error
 */
public record ValidationError(String field, String message) implements Serializable {

    /**
     * Creates an error.
     *
     * @throws NullPointerException any argument is {@code null}
     */
    public ValidationError {
        Objects.requireNonNull(field, "field");
        Objects.requireNonNull(message, "message");
    }
}
