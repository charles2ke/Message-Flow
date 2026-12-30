"""Notifications for MessageFlow."""

import asyncio
from collections.abc import Awaitable, Iterable
from enum import Enum
from typing import Callable, Generic, Optional, TypeVar

from ._cancellation import CancellationToken
from ._errors import PublishError

T = TypeVar("T")

# NotificationHandler: async callable reacting to a notification
NotificationHandler = Callable[[T, CancellationToken], Awaitable[None]]


class PublishStrategy(Enum):
    """How a NotificationPublisher invokes its handlers."""

    SEQUENTIAL = "sequential"
    """One after the other; the first failure stops the publication and is raised."""

    SEQUENTIAL_CONTINUE_ON_ERROR = "sequentialContinueOnError"
    """One after the other; every handler runs and the failures are aggregated."""

    PARALLEL = "parallel"
    """All at once; every handler runs and the failures are aggregated."""


class NotificationPublisher(Generic[T]):
    """
    Publishes a notification to every registered handler.

    Contrary to a chain, every handler receives the message and none of them produces a response.
    """

    def __init__(
        self,
        handlers: Iterable[NotificationHandler[T]],
        strategy: PublishStrategy = PublishStrategy.SEQUENTIAL,
    ) -> None:
        """
        Create a publisher.

        Args:
            handlers: Async callables (notification, cancellation_token), in invocation order.
            strategy: How the handlers are invoked.

        Raises:
            TypeError: A handler is not callable.
        """
        self._handlers = tuple(handlers)
        self._strategy = strategy
        if not all(callable(handler) for handler in self._handlers):
            raise TypeError("handlers must be async callables (notification, cancellation_token)")

    @property
    def count(self) -> int:
        """
        Get the number of handlers.

        Returns:
            The number of handlers.
        """
        return len(self._handlers)

    async def publish(
        self, notification: T, cancellation_token: Optional[CancellationToken] = None
    ) -> None:
        """
        Publish the notification to every handler. Without any handler nothing happens.

        Args:
            notification: The notification to publish.
            cancellation_token: A token used to cancel the operation.

        Raises:
            PublishError: Handlers failed and the strategy is not SEQUENTIAL.
            asyncio.CancelledError: The publication was cancelled, which takes precedence over the
                failures of the handlers.
        """
        token = cancellation_token or CancellationToken.none()
        token.throw_if_cancellation_requested()

        results: list[Optional[BaseException]] = []
        if self._strategy is PublishStrategy.PARALLEL:
            results = await asyncio.gather(
                *(_try_handle(handler, notification, token) for handler in self._handlers),
                return_exceptions=True,
            )
        else:
            for handler in self._handlers:
                token.throw_if_cancellation_requested()
                if self._strategy is PublishStrategy.SEQUENTIAL:
                    try:
                        await handler(notification, token)
                    except Exception:
                        token.throw_if_cancellation_requested()
                        raise
                else:
                    results.append(await _try_handle(handler, notification, token))

        failures = [result for result in results if isinstance(result, Exception)]
        for result in results:
            if result is not None and not isinstance(result, Exception):
                raise result
        if failures:
            token.throw_if_cancellation_requested()
            raise PublishError(failures)


async def _try_handle(
    handler: NotificationHandler[T], notification: T, token: CancellationToken
) -> Optional[Exception]:
    """Invoke a handler and return its failure, if any."""
    try:
        await handler(notification, token)
        return None
    except Exception as exception:
        return exception
