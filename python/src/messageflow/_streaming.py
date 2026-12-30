"""Streaming responses for MessageFlow."""

from collections.abc import AsyncIterable, AsyncIterator
from typing import Optional, TypeVar

from ._cancellation import CancellationToken
from ._chain import Chain

T = TypeVar("T")
I = TypeVar("I")  # noqa: E741


async def stream(
    chain: Chain[T, AsyncIterable[I]],
    request: T,
    cancellation_token: Optional[CancellationToken] = None,
) -> AsyncIterator[I]:
    """
    Send a request through a chain that responds with a stream, and yield its items.

    The chain runs when the iteration starts. Middlewares wrap the production of the stream, not its
    iteration: a retry, a timeout or a metric does not cover the items.

    Args:
        chain: A chain whose handlers return an async iterable.
        request: The request to process.
        cancellation_token: A token checked before every item.

    Yields:
        The items of the response.
    """
    token = cancellation_token or CancellationToken.none()
    items = (await chain.execute(request, token)).__aiter__()

    try:
        # Python 3.9 does not trace the async-for exhaustion arc into finally.
        async for item in items:  # pragma: no branch
            token.throw_if_cancellation_requested()
            yield item
    finally:
        # An async generator is not closed by abandoning its iteration
        close = getattr(items, "aclose", None)
        if close is not None:
            await close()
