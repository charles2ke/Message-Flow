"""Handlers discovered by the registry tests."""

from messageflow import HandlerBase, message_handler


@message_handler(chain="orders", order=10)
class LargeOrderHandler(HandlerBase[int, str]):
    """Handles large orders."""

    def can_handle(self, request):
        return request >= 100

    async def process(self, request, cancellation_token):
        return "large"


Alias = LargeOrderHandler


class UndeclaredHandler(LargeOrderHandler):
    """Inherits the declaration of its parent, which must not register it."""


@message_handler()
class OtherChainHandler(LargeOrderHandler):
    """Belongs to another chain."""
