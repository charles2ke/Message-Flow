"""Resilience primitives for MessageFlow."""

import random
import threading
import time
from dataclasses import dataclass
from enum import Enum
from typing import Callable, Optional

from ._errors import CircuitOpenError, is_failure


@dataclass(frozen=True)
class RetryOptions:
    """
    Configures the retry middleware. Delays are in seconds.

    Args:
        max_attempts: The maximum number of attempts, including the first one.
        base_delay: The delay before the first retry.
        max_delay: The upper bound of the delay between two attempts.
        backoff_factor: The factor the delay is multiplied by after every attempt.
        jitter: The fraction of the delay that is randomised, between 0 (none) and 1 (all of it).
        should_retry: Decides whether a failure is retried. By default every exception is, except
            cancellations, unhandled requests, invalid requests and requests rejected by a circuit
            breaker.
        random: The source of the jitter, returning a value between 0 and 1.

    Raises:
        ValueError: An option is out of range.
    """

    max_attempts: int = 3
    base_delay: float = 0.2
    max_delay: float = 30.0
    backoff_factor: float = 2.0
    jitter: float = 0.5
    should_retry: Callable[[BaseException], bool] = is_failure
    random: Callable[[], float] = random.random

    def __post_init__(self) -> None:
        if self.max_attempts < 1:
            raise ValueError("max_attempts must be at least 1")
        if self.base_delay < 0 or self.max_delay < 0:
            raise ValueError("base_delay and max_delay must not be negative")
        if self.backoff_factor < 1:
            raise ValueError("backoff_factor must be at least 1")
        if not 0 <= self.jitter <= 1:
            raise ValueError("jitter must be between 0 and 1")

    def get_delay(self, attempt: int) -> float:
        """
        Compute the delay that follows a failed attempt.

        Args:
            attempt: The number of the failed attempt, starting at 1.

        Returns:
            The delay before the next attempt, in seconds.

        Raises:
            ValueError: attempt is less than 1.
        """
        if attempt < 1:
            raise ValueError("attempt must be at least 1")
        if self.base_delay == 0:
            return 0.0

        try:
            delay = min(self.base_delay * self.backoff_factor ** (attempt - 1), self.max_delay)
        except OverflowError:
            delay = self.max_delay
        return delay * (1 - self.jitter * self.random())


class CircuitState(Enum):
    """The state of a CircuitBreaker."""

    CLOSED = "closed"
    """Requests are executed and consecutive failures are counted."""

    OPEN = "open"
    """Requests are rejected until the break duration elapses."""

    HALF_OPEN = "half_open"
    """A single request is executed to find out whether the circuit can close."""


class CircuitBreaker:
    """
    Stops sending requests to a failing dependency until it had time to recover.

    The breaker opens after a number of consecutive failures and rejects requests with
    CircuitOpenError. Once the break duration elapsed it lets a single request through: the circuit
    closes when it succeeds and opens again when it fails. Cancellations, unhandled requests and
    invalid requests are not failures. The breaker is thread-safe and holds the state of one
    dependency, so share the same instance between every chain calling that dependency.
    """

    def __init__(
        self,
        failure_threshold: int,
        break_duration: float,
        clock: Callable[[], float] = time.monotonic,
    ) -> None:
        """
        Create a closed circuit breaker.

        Args:
            failure_threshold: The number of consecutive failures that opens the circuit.
            break_duration: How long the circuit stays open, in seconds.
            clock: Returns the current time, in seconds.

        Raises:
            ValueError: failure_threshold is less than 1 or break_duration is not positive.
        """
        if failure_threshold < 1:
            raise ValueError("failure_threshold must be at least 1")
        if not break_duration > 0:
            raise ValueError("break_duration must be positive")

        self._failure_threshold = failure_threshold
        self._break_duration = break_duration
        self._clock = clock
        self._lock = threading.Lock()
        self._state = CircuitState.CLOSED
        self._failures = 0
        self._opened_at = 0.0
        self._probing = False
        # Incremented on every transition, so that a request which started before a transition
        # cannot change the state the breaker moved to in the meantime.
        self._generation = 0

    @property
    def state(self) -> CircuitState:
        """
        Get the current state of the circuit.

        Returns:
            The state of the circuit.
        """
        with self._lock:
            self._half_open_when_elapsed()
            return self._state

    def _enter(self) -> int:
        """Ask to execute a request and return the permit to report its outcome with."""
        with self._lock:
            self._half_open_when_elapsed()
            if self._state is CircuitState.OPEN or self._probing:
                raise CircuitOpenError()
            self._probing = self._state is CircuitState.HALF_OPEN
            return self._generation

    def _exit(self, permit: int, error: Optional[BaseException]) -> None:
        """Report the outcome of a request."""
        with self._lock:
            if permit != self._generation:
                return

            self._probing = False
            if error is None:
                self._failures = 0
                if self._state is CircuitState.HALF_OPEN:
                    self._transition_to(CircuitState.CLOSED)
            elif is_failure(error):
                self._failures += 1
                half_open = self._state is CircuitState.HALF_OPEN
                if half_open or self._failures >= self._failure_threshold:
                    self._opened_at = self._clock()
                    self._transition_to(CircuitState.OPEN)

    def _half_open_when_elapsed(self) -> None:
        elapsed = self._clock() - self._opened_at
        if self._state is CircuitState.OPEN and elapsed >= self._break_duration:
            self._transition_to(CircuitState.HALF_OPEN)

    def _transition_to(self, state: CircuitState) -> None:
        self._state = state
        self._failures = 0
        self._generation += 1
