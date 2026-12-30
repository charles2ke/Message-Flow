"""ChainBuilder implementation for MessageFlow."""

import asyncio
import inspect
import time
from collections.abc import Awaitable, Iterable, Sequence
from contextvars import ContextVar
from typing import Callable, Generic, NamedTuple, Optional, TypeVar, Union

from ._cancellation import CancellationToken, CancellationTokenSource
from ._chain import Chain
from ._diagnostics import ChainLogger, ChainLogLevel, ChainMetrics, ChainTracer
from ._errors import (
    ChainTimeoutError,
    RequestValidationError,
    UnhandledRequestError,
    ValidationError,
)
from ._handlers import Handler, NextHandler
from ._introspection import ChainNode, ChainNodeKind
from ._resilience import CircuitBreaker, RetryOptions

T = TypeVar("T")
R = TypeVar("R")

# Observer: receives the name of the handler that produced each response
Observer = Callable[[str], None]
_active_observers: ContextVar[tuple[Observer, ...]] = ContextVar(
    "messageflow_active_observers", default=()
)

# Composer: function that takes a terminal NextHandler, and an Observer or None when the pipeline is
# not observed, and returns a composed NextHandler
Composer = Callable[..., NextHandler[T, R]]

# Validator: returns the errors of the request, or an empty sequence when it is valid
Validator = Callable[[T, CancellationToken], Awaitable[Sequence[ValidationError]]]

# UnhandledSink: observes a request no handler accepted
UnhandledSink = Callable[[T, CancellationToken], Awaitable[None]]


class _Step(NamedTuple):
    """A configured step of a builder."""

    node: ChainNode
    compose: Composer
    observer: Optional[Observer] = None


class ComposedChain(Chain[T, R]):
    """
    Default Chain implementation. The handler pipeline is composed once, at build time, so
    execution is a simple delegate call.

    Args:
        T: The type of the request flowing through the chain.
        R: The type of the response produced by the chain.
    """

    def __init__(
        self,
        composer: Composer[T, R],
        handler_count: int,
        description: Optional[ChainNode] = None,
        unhandled_sink: Optional[UnhandledSink[T]] = None,
        nested_composer: Optional[Composer[T, R]] = None,
    ) -> None:
        """
        Create a composed chain.

        Args:
            composer: The open composition turning the terminal step into the executable pipeline.
            handler_count: The number of handlers in the chain.
            description: The composition of the chain.
            unhandled_sink: Observes the requests no handler accepted.
        """
        self._composer = composer
        self._count = handler_count
        self._description = description or ChainNode("chain", ChainNodeKind.CHAIN)
        self._unhandled_sink = unhandled_sink
        self._nested_composer = nested_composer or composer
        self._pipeline = composer(self._unhandled)

    def describe(self) -> ChainNode:
        """
        Describe the handlers, branches and merged chains of this chain.

        Returns:
            The composition of the chain.
        """
        return self._description

    def composer(self) -> Composer[T, R]:
        """
        Get the open composition of the chain.

        It turns the step invoked when no handler of this chain accepted the request into the
        executable pipeline. It allows the chain to be merged into another chain without re-running
        its builder.

        Returns:
            The open composition of the chain.
        """
        return self._composer

    @property
    def count(self) -> int:
        """
        Get the number of handlers in the chain, excluding the terminal fallback.

        Returns:
            The number of handlers in the chain.
        """
        return self._count

    async def execute(
        self,
        request: T,
        cancellation_token: Optional[CancellationToken] = None,
    ) -> R:
        """
        Send a request through the chain.

        Args:
            request: The request to process.
            cancellation_token: A token used to cancel the operation.

        Returns:
            The response produced by the first handler that accepted the request.

        Raises:
            UnhandledRequestError: No handler accepted the request and no fallback was configured.
        """
        if cancellation_token is None:
            cancellation_token = CancellationToken.none()
        ambient_token = _active_observers.set(())
        try:
            return await self._pipeline(request, cancellation_token)
        finally:
            _active_observers.reset(ambient_token)

    async def _unhandled(self, request: T, cancellation_token: CancellationToken) -> R:
        """Terminal handler that raises UnhandledRequestError."""
        if self._unhandled_sink is not None:
            await self._unhandled_sink(request, cancellation_token)
        raise UnhandledRequestError()


class ChainBuilder(Generic[T, R]):
    """
    Builds an immutable Chain from an ordered set of handlers.

    Args:
        T: The type of the request flowing through the chain.
        R: The type of the response produced by the chain.
    """

    def __init__(self) -> None:
        """Create a new, empty chain builder."""
        self._steps: list[_Step] = []
        self._fallback: Optional[NextHandler[T, R]] = None
        self._unhandled_sink: Optional[UnhandledSink[T]] = None

    def use(
        self,
        handler: Union[
            Handler[T, R],
            Callable[[T, NextHandler[T, R], CancellationToken], Awaitable[R]],
            "ChainBuilder[T, R]",
            Chain[T, R],
        ],
        name: Optional[str] = None,
    ) -> "ChainBuilder[T, R]":
        """
        Append a handler to the end of the chain.

        Accepts Handler instances, callable handlers (async functions),
        other ChainBuilder instances, or already built Chain instances.

        Args:
            handler: The handler, builder, or chain to append.
            name: The name identifying the handler in describe() and in the metrics; defaults to
                the name of its class or function. Merged builders and chains are not renamed.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: handler is None or invalid.
        """
        if handler is None:
            raise TypeError("handler must not be None")

        # Check if it's another ChainBuilder
        if isinstance(handler, ChainBuilder):
            self._steps.append(
                _Step(handler._describe(), handler._create_composer(propagate_observer=True))
            )
            return self

        # Check if it's a Chain
        if isinstance(handler, Chain):
            if isinstance(handler, ComposedChain):
                self._steps.append(_Step(handler.describe(), handler._nested_composer))
                return self

            # Custom Chain implementation - execute as-is and terminate
            async def external_chain(
                request: T, ignored_next: NextHandler[T, R], token: CancellationToken
            ) -> R:
                ambient_token = _active_observers.set(())
                try:
                    return await handler.execute(request, token)
                finally:
                    _active_observers.reset(ambient_token)

            return self._add(name or type(handler).__name__, ChainNodeKind.EXTERNAL, external_chain)

        # Check if it's a Handler instance
        if isinstance(handler, Handler):
            return self._add(name or type(handler).__name__, ChainNodeKind.HANDLER, handler.handle)

        # Check if it's a callable
        if callable(handler):
            # Only coroutine callables can be awaited by the composed chain
            if not (
                inspect.iscoroutinefunction(handler)
                or inspect.iscoroutinefunction(handler.__call__)
            ):
                raise TypeError(
                    "handler must be an async callable (request, next_handler, cancellation_token)"
                )

            default_name = getattr(handler, "__name__", type(handler).__name__)
            return self._add(name or default_name, ChainNodeKind.HANDLER, handler)

        raise TypeError("handler must be a Handler, callable, ChainBuilder, or Chain")

    def use_when(
        self,
        predicate: Callable[[T], bool],
        handler: NextHandler[T, R],
        name: str = "when",
    ) -> "ChainBuilder[T, R]":
        """
        Append a handler that only runs when predicate matches the request.

        Otherwise the request flows to the next handler.

        Args:
            predicate: Decides whether the handler is responsible for the request.
            handler: Produces the response for accepted requests.
            name: The name identifying the handler in describe() and in the metrics.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: predicate or handler is None.
        """
        if predicate is None:
            raise TypeError("predicate must not be None")
        if handler is None:
            raise TypeError("handler must not be None")

        async def conditional_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            if predicate(request):
                return await handler(request, cancellation_token)
            else:
                return await next_handler(request, cancellation_token)

        return self.use(conditional_handler, name)

    def use_branch(
        self,
        predicate: Callable[[T], bool],
        configure: Callable[["ChainBuilder[T, R]"], None],
        name: str = "branch",
    ) -> "ChainBuilder[T, R]":
        """
        Append a nested sub-chain that only runs when predicate matches the request.

        When the predicate does not match, the request skips the branch entirely and flows to
        the next handler of the parent chain. When it does match but no handler of the branch
        accepts the request, the request falls through to the next handler of the parent chain
        as well — unless the branch configures its own fallback, which then becomes the
        terminal step of the branch.

        Args:
            predicate: Decides whether the request enters the branch.
            configure: Adds the handlers of the branch to the supplied builder.
            name: The name identifying the branch in describe().

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: predicate or configure is None.
        """
        if predicate is None:
            raise TypeError("predicate must not be None")
        if configure is None:
            raise TypeError("configure must not be None")

        branch = ChainBuilder[T, R]()
        configure(branch)
        branch_composer = branch._create_composer(propagate_observer=True)

        def branch_step_composer(
            next_handler: NextHandler[T, R], observer: Optional[Observer]
        ) -> NextHandler[T, R]:
            branch_pipeline = branch_composer(next_handler, observer)

            async def wrapper(request: T, token: CancellationToken) -> R:
                if predicate(request):
                    return await branch_pipeline(request, token)
                else:
                    return await next_handler(request, token)

            return wrapper

        node = branch._describe(name, ChainNodeKind.BRANCH)
        self._steps.append(_Step(node, branch_step_composer))
        return self

    def use_logging(
        self,
        logger: ChainLogger,
        level: ChainLogLevel = ChainLogLevel.DEBUG,
        chain_name: str = "MessageFlow",
    ) -> "ChainBuilder[T, R]":
        """
        Append a middleware that logs the start, completion and failure of every request.

        Only the chain name and durations are logged; the request itself is never written to
        the log, so no payload can leak into log storage. Failures are logged at
        ChainLogLevel.ERROR and the exception is propagated unchanged.

        Args:
            logger: The logger receiving the entries.
            level: The level used for the start and completion entries.
            chain_name: The name identifying the chain in the log entries.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: Any argument is None.
        """
        if logger is None:
            raise TypeError("logger must not be None")
        if level is None:
            raise TypeError("level must not be None")
        if chain_name is None:
            raise TypeError("chain_name must not be None")

        async def logging_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            if logger.is_enabled(level):
                logger.log(level, f"Executing chain {chain_name}.", None)

            timestamp = time.perf_counter()

            try:
                response = await next_handler(request, cancellation_token)
            except BaseException as exception:
                self._log_failure(logger, chain_name, timestamp, exception)
                raise

            if logger.is_enabled(level):
                elapsed_ms = (time.perf_counter() - timestamp) * 1000
                logger.log(level, f"Executed chain {chain_name} in {elapsed_ms:.3f} ms.", None)

            return response

        return self._add("logging", ChainNodeKind.MIDDLEWARE, logging_handler)

    def use_tracing(
        self,
        tracer: ChainTracer,
        span_name: str = "MessageFlow.Execute",
        request_type: Optional[str] = None,
        response_type: Optional[str] = None,
    ) -> "ChainBuilder[T, R]":
        """
        Append a middleware that wraps the remainder of the chain in a ChainSpan.

        Failures mark the span as failed and propagate the exception unchanged. The span is always
        ended, whether the request succeeded or not.

        Args:
            tracer: The tracer creating the spans.
            span_name: The name of the created span.
            request_type: The request type reported on the span, may be None.
            response_type: The response type reported on the span, may be None.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: tracer or span_name is None.
            ValueError: span_name is empty.
        """
        if tracer is None:
            raise TypeError("tracer must not be None")
        if span_name is None:
            raise TypeError("span_name must not be None")
        if not span_name:
            raise ValueError("span_name must not be empty.")

        async def tracing_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            span = tracer.start_span(span_name, request_type, response_type)
            if span is None:
                raise TypeError("ChainTracer.start_span must not return None")

            try:
                response = await next_handler(request, cancellation_token)
                span.set_ok()
                return response
            except BaseException as exception:
                span.set_error(exception)
                raise
            finally:
                span.close()

        return self._add("tracing", ChainNodeKind.MIDDLEWARE, tracing_handler)

    def use_metrics(
        self, metrics: ChainMetrics, chain_name: str = "MessageFlow"
    ) -> "ChainBuilder[T, R]":
        """
        Append a middleware that records the metrics of the remainder of the chain.

        Every request is recorded with its outcome and duration, and every response with the name of
        the handler that produced it. The request itself is never recorded.

        Args:
            metrics: Receives the measurements.
            chain_name: The name identifying the chain.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: Any argument is None.
        """
        if metrics is None:
            raise TypeError("metrics must not be None")
        if chain_name is None:
            raise TypeError("chain_name must not be None")

        async def metrics_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            timestamp = time.perf_counter()
            outcome = "completed"

            try:
                return await next_handler(request, cancellation_token)
            except UnhandledRequestError:
                outcome = "unhandled"
                raise
            except asyncio.CancelledError:
                outcome = "cancelled"
                raise
            except BaseException:
                outcome = "failed"
                raise
            finally:
                metrics.record_request(chain_name, outcome, time.perf_counter() - timestamp)

        return self._add(
            "metrics",
            ChainNodeKind.MIDDLEWARE,
            metrics_handler,
            lambda handler_name: metrics.record_handled(chain_name, handler_name),
        )

    def use_validation(
        self,
        validators: Iterable[Validator[T]],
        on_invalid: Optional[Callable[[T, Sequence[ValidationError]], R]] = None,
    ) -> "ChainBuilder[T, R]":
        """
        Append a middleware that stops invalid requests before the remainder of the chain.

        Every validator runs, in order, and their errors are aggregated.

        Args:
            validators: Async callables (request, cancellation_token) returning the errors of the
                request, empty when it is valid.
            on_invalid: Creates the response of an invalid request from its errors. Without it, the
                chain raises RequestValidationError.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: validators is None or contains something that is not callable.
        """
        if validators is None:
            raise TypeError("validators must not be None")
        snapshot = tuple(validators)
        if not all(callable(validator) for validator in snapshot):
            raise TypeError("validators must be async callables (request, cancellation_token)")

        async def validation_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            errors: list[ValidationError] = []
            for validator in snapshot:
                errors.extend(await validator(request, cancellation_token))

            if not errors:
                return await next_handler(request, cancellation_token)
            if on_invalid is None:
                raise RequestValidationError(errors)
            return on_invalid(request, errors)

        return self._add("validation", ChainNodeKind.MIDDLEWARE, validation_handler)

    def use_timeout(self, timeout: float) -> "ChainBuilder[T, R]":
        """
        Append a middleware that raises ChainTimeoutError when the remainder takes too long.

        When the timeout elapses the token received by the remainder of the chain is cancelled and
        so is the task executing it. A handler that suppresses the cancellation is abandoned, and a
        handler that blocks the event loop cannot be timed out. Register the retry before the
        timeout to limit each attempt, or after it to limit all the attempts together.

        Args:
            timeout: The time the remainder of the chain has to complete, in seconds.

        Returns:
            The same builder instance, for chaining.

        Raises:
            ValueError: timeout is not positive.
        """
        if not timeout > 0:
            raise ValueError("timeout must be positive")

        async def timeout_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            source = CancellationTokenSource(cancellation_token)
            task = asyncio.ensure_future(next_handler(request, source.token()))

            try:
                completed, _ = await asyncio.wait({task}, timeout=timeout)
                if completed:
                    return task.result()
                raise ChainTimeoutError(timeout)
            finally:
                if not task.done():
                    source.cancel()
                    task.cancel()
                    task.add_done_callback(_retrieve_exception)

        return self._add("timeout", ChainNodeKind.MIDDLEWARE, timeout_handler)

    def use_retry(self, options: Optional[RetryOptions] = None) -> "ChainBuilder[T, R]":
        """
        Append a middleware that executes the remainder of the chain again when it fails.

        The last failure is raised unchanged. Nothing is retried once the token is cancelled; a
        token cancelled during a delay is noticed when the delay ends, while cancelling the task
        interrupts it. The handlers after the middleware can run several times for one request, so
        they must be idempotent.

        Args:
            options: The options; defaults to three attempts.

        Returns:
            The same builder instance, for chaining.
        """
        retry = options or RetryOptions()

        async def retry_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            attempt = 1
            while True:
                try:
                    return await next_handler(request, cancellation_token)
                except Exception as exception:
                    if (
                        attempt >= retry.max_attempts
                        or cancellation_token.is_cancellation_requested()
                        or not retry.should_retry(exception)
                    ):
                        raise

                await asyncio.sleep(retry.get_delay(attempt))
                cancellation_token.throw_if_cancellation_requested()
                attempt += 1

        return self._add("retry", ChainNodeKind.MIDDLEWARE, retry_handler)

    def use_circuit_breaker(self, circuit_breaker: CircuitBreaker) -> "ChainBuilder[T, R]":
        """
        Append a middleware that raises CircuitOpenError while circuit_breaker is open.

        Args:
            circuit_breaker: The breaker, shared by every chain calling the same dependency.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: circuit_breaker is None.
        """
        if circuit_breaker is None:
            raise TypeError("circuit_breaker must not be None")

        async def circuit_breaker_handler(
            request: T,
            next_handler: NextHandler[T, R],
            cancellation_token: CancellationToken,
        ) -> R:
            permit = circuit_breaker._enter()
            try:
                response = await next_handler(request, cancellation_token)
            except BaseException as exception:
                circuit_breaker._exit(permit, exception)
                raise
            circuit_breaker._exit(permit, None)
            return response

        return self._add("circuitBreaker", ChainNodeKind.MIDDLEWARE, circuit_breaker_handler)

    def with_unhandled_sink(self, sink: UnhandledSink[T]) -> "ChainBuilder[T, R]":
        """
        Set the sink observing every request no handler accepted, for example a dead-letter queue.

        The sink runs before the fallback, or before UnhandledRequestError is raised when there is
        none, and does not change the outcome. An exception raised by the sink propagates, so a
        request is never dropped silently. When the chain is merged into another one without a
        fallback of its own, its unhandled requests flow to the parent chain and are therefore
        reported to the sink of the parent instead.

        Args:
            sink: Async callable (request, cancellation_token) observing the request.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: sink is None.
        """
        if sink is None:
            raise TypeError("sink must not be None")

        self._unhandled_sink = sink
        return self

    def with_fallback(self, fallback: NextHandler[T, R]) -> "ChainBuilder[T, R]":
        """
        Set the terminal step invoked when no handler accepted the request.

        Without a fallback the chain raises UnhandledRequestError instead.

        Args:
            fallback: The terminal handler.

        Returns:
            The same builder instance, for chaining.

        Raises:
            TypeError: fallback is None.
        """
        if fallback is None:
            raise TypeError("fallback must not be None")

        self._fallback = fallback
        return self

    def build(self) -> Chain[T, R]:
        """
        Compose the configured handlers into an immutable chain.

        Returns:
            The composed chain.
        """
        return ComposedChain(
            self._create_composer(),
            len(self._steps),
            self._describe(),
            self._unhandled_sink,
            self._create_composer(propagate_observer=True),
        )

    def _add(
        self,
        name: str,
        kind: ChainNodeKind,
        handler: Callable[[T, NextHandler[T, R], CancellationToken], Awaitable[R]],
        handler_observer: Optional[Observer] = None,
    ) -> "ChainBuilder[T, R]":
        """Append a step; handler_observer observes the steps registered after it."""

        def composer(
            next_handler: NextHandler[T, R], observer: Optional[Observer]
        ) -> NextHandler[T, R]:
            return _observe(name, handler, next_handler, observer)

        self._steps.append(_Step(ChainNode(name, kind), composer, handler_observer))
        return self

    def _describe(
        self, name: str = "chain", kind: ChainNodeKind = ChainNodeKind.CHAIN
    ) -> ChainNode:
        """Describe the configured steps."""
        children = tuple(step.node for step in self._steps)
        return ChainNode(name, kind, self._fallback is not None, children)

    def _create_composer(self, propagate_observer: bool = False) -> Composer[T, R]:
        """
        Snapshot the configured handlers into an open composition.

        Returns:
            The open composition of the configured handlers.
        """
        # Snapshot the current state
        snapshot = list(self._steps)
        fallback = self._fallback
        unhandled_sink = self._unhandled_sink
        local_observer = None
        for step in snapshot:
            local_observer = _combine(local_observer, step.observer)

        def composer(
            terminal: NextHandler[T, R], observer: Optional[Observer] = None
        ) -> NextHandler[T, R]:
            if propagate_observer and local_observer is not None:
                terminal = _with_active_observer(terminal, local_observer)

            # An observer only sees the steps registered after it, so the observers accumulate from
            # the first step to the last one before composing in the opposite direction.
            observers = []
            for step in snapshot:
                observers.append(observer)
                observer = _combine(observer, step.observer)

            pipeline = terminal
            if fallback is not None:
                pipeline = _compose_fallback(fallback, unhandled_sink, observer)

            # Apply steps in reverse order
            for step, step_observer in zip(reversed(snapshot), reversed(observers)):
                pipeline = step.compose(pipeline, step_observer)

            return pipeline

        return composer

    @staticmethod
    def _log_failure(
        logger: ChainLogger,
        chain_name: str,
        timestamp: float,
        error: BaseException,
    ) -> None:
        """Log a chain failure."""
        if logger.is_enabled(ChainLogLevel.ERROR):
            elapsed_ms = (time.perf_counter() - timestamp) * 1000
            logger.log(
                ChainLogLevel.ERROR,
                f"Chain {chain_name} failed after {elapsed_ms:.3f} ms.",
                error,
            )


def _combine(first: Optional[Observer], second: Optional[Observer]) -> Optional[Observer]:
    """Combine two optional observers."""
    if first is None or second is None:
        return first or second

    def combined(name: str) -> None:
        first(name)
        second(name)

    return combined


def _compose_fallback(
    fallback: NextHandler[T, R],
    unhandled_sink: Optional[UnhandledSink[T]],
    observer: Optional[Observer],
) -> NextHandler[T, R]:
    """Report the requests reaching the fallback to the sink and to the observer."""

    async def wrapper(request: T, token: CancellationToken) -> R:
        if unhandled_sink is not None:
            await unhandled_sink(request, token)
        response = await fallback(request, token)
        _notify_observers(observer, "fallback")
        return response

    return wrapper


def _observe(
    name: str,
    handler: Callable[[T, NextHandler[T, R], CancellationToken], Awaitable[R]],
    next_handler: NextHandler[T, R],
    observer: Optional[Observer],
) -> NextHandler[T, R]:
    """Report the handler as the one that produced the response unless it delegated."""

    async def wrapper(request: T, token: CancellationToken) -> R:
        if observer is None and not _active_observers.get():
            return await handler(request, next_handler, token)
        return await observe(request, token)

    async def observe(request: T, token: CancellationToken) -> R:
        delegated = False

        def tracked_next(next_request: T, next_token: CancellationToken) -> Awaitable[R]:
            nonlocal delegated
            delegated = True
            return next_handler(next_request, next_token)

        response = await handler(request, tracked_next, token)
        if not delegated:
            _notify_observers(observer, name)
        return response

    return wrapper


def _notify_observers(observer: Optional[Observer], name: str) -> None:
    """Notify composed observers and observers active for this invocation."""
    if observer is not None:
        observer(name)
    for active_observer in _active_observers.get():
        active_observer(name)


def _with_active_observer(next_handler: NextHandler[T, R], observer: Observer) -> NextHandler[T, R]:
    """Propagate a nested chain's observers only while its continuation is executing."""

    async def wrapper(request: T, token: CancellationToken) -> R:
        active = _active_observers.get()
        context_token = _active_observers.set(active + (observer,))
        try:
            return await next_handler(request, token)
        finally:
            _active_observers.reset(context_token)

    return wrapper


def _retrieve_exception(task: "asyncio.Future[R]") -> None:
    """Mark the exception of an abandoned task as retrieved, so asyncio does not log it."""
    if not task.cancelled():
        task.exception()


# Export a convenience factory function
def create_chain() -> ChainBuilder[T, R]:
    """
    Create a builder for a chain that turns a request into a response.

    Returns:
        A new, empty builder.
    """
    return ChainBuilder()


__all__ = ["ChainBuilder", "ComposedChain", "create_chain"]
