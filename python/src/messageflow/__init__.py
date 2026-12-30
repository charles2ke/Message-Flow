"""
MessageFlow for Python.

A small, dependency-free Chain of Responsibility library.

MessageFlow lets you compose an ordered set of handlers into an immutable chain. A request travels
through the chain until a handler accepts it; unhandled requests either hit a configured fallback or
raise UnhandledRequestError. The pipeline is composed once at build time, so executing a request is
just a function call.
"""

from ._builder import ChainBuilder, ComposedChain, UnhandledSink, Validator, create_chain
from ._cancellation import CancellationToken, CancellationTokenSource
from ._chain import Chain
from ._diagnostics import (
    ChainDiagnostics,
    ChainLogger,
    ChainLogLevel,
    ChainMetrics,
    ChainSpan,
    ChainTracer,
)
from ._errors import (
    ChainTimeoutError,
    CircuitOpenError,
    DuplicateHandlerError,
    PublishError,
    RequestValidationError,
    UnhandledRequestError,
    ValidationError,
)
from ._handlers import Handler, HandlerBase, NextHandler
from ._introspection import ChainNode, ChainNodeKind
from ._notifications import NotificationHandler, NotificationPublisher, PublishStrategy
from ._registry import HandlerRegistration, HandlerRegistry, message_handler
from ._resilience import CircuitBreaker, CircuitState, RetryOptions
from ._streaming import stream

__version__ = "1.0.0"

__all__ = [
    # Core chain types
    "Chain",
    "ChainBuilder",
    "ComposedChain",
    "create_chain",
    # Handler types
    "Handler",
    "HandlerBase",
    "NextHandler",
    # Handler discovery
    "HandlerRegistration",
    "HandlerRegistry",
    "message_handler",
    # Validation
    "Validator",
    "ValidationError",
    "RequestValidationError",
    # Resilience
    "RetryOptions",
    "CircuitBreaker",
    "CircuitState",
    "ChainTimeoutError",
    "CircuitOpenError",
    # Notifications and streaming
    "NotificationHandler",
    "NotificationPublisher",
    "PublishStrategy",
    "PublishError",
    "stream",
    # Introspection
    "ChainNode",
    "ChainNodeKind",
    # Cancellation
    "CancellationToken",
    "CancellationTokenSource",
    # Diagnostics
    "ChainLogger",
    "ChainLogLevel",
    "ChainTracer",
    "ChainSpan",
    "ChainDiagnostics",
    "ChainMetrics",
    "UnhandledSink",
    # Errors
    "DuplicateHandlerError",
    "UnhandledRequestError",
]
