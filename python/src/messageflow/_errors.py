"""Exception types for MessageFlow."""

from collections.abc import Sequence
from dataclasses import dataclass


class UnhandledRequestError(RuntimeError):
    """Raised when no handler of a chain accepted the request and no fallback was configured."""

    def __init__(self, message: str = "No handler in the chain handled the request.") -> None:
        """
        Create an exception with the given message.

        Args:
            message: The message describing the error.
        """
        super().__init__(message)


class RequestValidationError(ValueError):
    """Raised by the validation middleware when a request is invalid."""

    def __init__(self, errors: Sequence["ValidationError"]) -> None:
        """
        Create an exception carrying the validation errors.

        Args:
            errors: The errors reported by every validator, in registration order.
        """
        super().__init__(f"The request failed validation with {len(errors)} error(s).")
        self.errors = tuple(errors)


@dataclass(frozen=True)
class ValidationError:
    """
    A reason why a request is invalid. It is a value, not an exception.

    Args:
        field: The invalid field, or an empty string when the error concerns the whole request.
        message: The message describing the error.
    """

    field: str
    message: str


class ChainTimeoutError(TimeoutError):
    """Raised by the timeout middleware when the remainder of the chain takes too long."""

    def __init__(self, timeout: float) -> None:
        """
        Create an exception for the given timeout.

        Args:
            timeout: The timeout that elapsed, in seconds.
        """
        super().__init__("The chain did not complete within the configured timeout.")
        self.timeout = timeout


class CircuitOpenError(RuntimeError):
    """Raised by the circuit breaker middleware when it rejects a request."""

    def __init__(self) -> None:
        """Create the exception."""
        super().__init__("The circuit is open; the request was not executed.")


class PublishError(Exception):
    """Raised when handlers of a notification failed and the strategy aggregates the failures."""

    def __init__(self, errors: Sequence[Exception]) -> None:
        """
        Create an exception carrying the failures.

        Args:
            errors: The failures, in handler order.
        """
        super().__init__(f"{len(errors)} notification handler(s) failed.")
        self.errors = tuple(errors)


class DuplicateHandlerError(ValueError):
    """Raised when two handlers are registered under the same name."""

    def __init__(self, name: str) -> None:
        """
        Create an exception for the given name.

        Args:
            name: The name that is already registered.
        """
        super().__init__(f"A handler named '{name}' is already registered.")
        self.name = name


def is_failure(error: BaseException) -> bool:
    """
    Tell the failure of a dependency apart from outcomes a resilience policy must not react to.

    Args:
        error: The exception to classify.

    Returns:
        False for cancellations, unhandled requests, invalid requests and requests rejected by a
        circuit breaker.
    """
    return isinstance(error, Exception) and not isinstance(
        error, (UnhandledRequestError, RequestValidationError, CircuitOpenError)
    )
