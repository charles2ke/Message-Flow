"""A handler in a nested module."""

from messageflow import HandlerBase, message_handler

from .. import LargeOrderHandler

IMPORTED = LargeOrderHandler


@message_handler(chain="orders", order=-1, name="small")
class SmallOrderHandler(HandlerBase[int, str]):
    """Handles small orders."""

    def __init__(self, response="small"):
        self.response = response

    def can_handle(self, request):
        return request < 100

    async def process(self, request, cancellation_token):
        return self.response
