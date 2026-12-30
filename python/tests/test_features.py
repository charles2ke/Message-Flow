"""Tests for the behaviour the shared conformance scenarios do not cover."""

import asyncio

import pytest

from messageflow import (
    CancellationTokenSource,
    Chain,
    ChainBuilder,
    ChainMetrics,
    ChainNode,
    ChainNodeKind,
    ChainTimeoutError,
    CircuitBreaker,
    CircuitOpenError,
    CircuitState,
    ComposedChain,
    DuplicateHandlerError,
    Handler,
    HandlerRegistration,
    HandlerRegistry,
    NotificationPublisher,
    PublishStrategy,
    RetryOptions,
    UnhandledRequestError,
    stream,
)

from . import handlers


class RecordingMetrics(ChainMetrics):
    """Records the measurements."""

    def __init__(self):
        self.entries = []

    def record_request(self, chain_name, outcome, duration):
        self.entries.append((chain_name, outcome))

    def record_handled(self, chain_name, handler_name):
        self.entries.append((chain_name, handler_name))


class CustomChain(Chain):
    """An opaque chain."""

    @property
    def count(self):
        return 1

    async def execute(self, request, cancellation_token=None):
        return request


class PassThrough(Handler):
    """Delegates every request."""

    async def handle(self, request, next_handler, cancellation_token):
        return await next_handler(request, cancellation_token)


async def echo(request, token):
    return request


async def fail_or_echo(request, token):
    if request == "fail":
        raise RuntimeError("boom")
    return request


class TestIntrospection:
    def test_default_names(self):
        async def audit(request, next_handler, token):
            return await next_handler(request, token)

        node = (
            ChainBuilder()
            .use(PassThrough())
            .use(audit)
            .use_when(lambda request: True, echo)
            .use_branch(lambda request: True, lambda branch: None)
            .use(CustomChain())
            .build()
            .describe()
        )

        names = [child.name for child in node.children]
        assert names == ["PassThrough", "audit", "when", "branch", "CustomChain"]
        assert "unhandled" not in node.to_mermaid()

    def test_custom_chain_is_external(self):
        assert CustomChain().describe() == ChainNode("CustomChain", ChainNodeKind.EXTERNAL)

    def test_composed_chain_without_description(self):
        def composer(terminal):
            return terminal

        chain = ComposedChain(composer, 0)

        assert chain.describe() == ChainNode("chain", ChainNodeKind.CHAIN)
        assert chain.composer() is composer


class TestMetrics:
    def test_unobserved_handlers_reuse_continuation(self):
        continuations = []

        async def passthrough(request, next_handler, token):
            continuations.append(next_handler)
            return await next_handler(request, token)

        chain = ChainBuilder().use(passthrough).use_when(lambda _: True, echo).build()

        assert asyncio.run(chain.execute("a")) == "a"
        assert asyncio.run(chain.execute("b")) == "b"
        assert continuations[0] is continuations[1]

    def test_nested_metrics_observe_the_same_handler(self):
        metrics = RecordingMetrics()
        chain = (
            ChainBuilder()
            .use_metrics(metrics, "outer")
            .use_metrics(metrics, "inner")
            .with_fallback(echo)
            .build()
        )

        asyncio.run(chain.execute("a"))

        assert metrics.entries == [
            ("outer", "fallback"),
            ("inner", "fallback"),
            ("inner", "completed"),
            ("outer", "completed"),
        ]

    def test_cancelled_request(self):
        async def cancel(request, token):
            raise asyncio.CancelledError()

        metrics = RecordingMetrics()
        chain = ChainBuilder().use_metrics(metrics, "chain").with_fallback(cancel).build()

        with pytest.raises(asyncio.CancelledError):
            asyncio.run(chain.execute("a"))

        assert metrics.entries == [("chain", "cancelled")]

    def test_branch_metrics_follow_only_entered_branch_fallthroughs(self):
        async def run():
            metrics = RecordingMetrics()
            both_reached = asyncio.Event()
            reached = []

            async def parent_handler(request, token):
                reached.append(request)
                if len(reached) == 2:
                    both_reached.set()
                await both_reached.wait()
                return request

            def configure(branch):
                branch.use_metrics(metrics, "branch").use_when(
                    lambda request: False, echo, "branch-handler"
                )

            chain = (
                ChainBuilder()
                .use_branch(lambda request: request == "entered", configure)
                .use_when(lambda request: True, parent_handler, "parent-handler")
                .build()
            )

            assert await asyncio.gather(chain.execute("entered"), chain.execute("skipped")) == [
                "entered",
                "skipped",
            ]
            return metrics.entries

        entries = asyncio.run(run())

        assert entries.count(("branch", "parent-handler")) == 1
        assert entries.count(("branch", "completed")) == 1

    def test_independent_chain_execution_isolates_ambient_branch_metrics(self):
        branch_metrics = RecordingMetrics()
        helper_metrics = RecordingMetrics()
        helper = (
            ChainBuilder()
            .use_metrics(helper_metrics, "helper")
            .use_when(lambda request: True, echo, "helper-handler")
            .build()
        )

        async def parent_handler(request, token):
            return await helper.execute(request)

        def configure(branch):
            branch.use_metrics(branch_metrics, "branch").use_when(
                lambda request: False, echo, "branch-handler"
            )

        chain = (
            ChainBuilder()
            .use_branch(lambda request: True, configure)
            .use_when(lambda request: True, parent_handler, "parent-handler")
            .build()
        )

        assert asyncio.run(chain.execute("a")) == "a"

        assert ("branch", "parent-handler") in branch_metrics.entries
        assert ("branch", "completed") in branch_metrics.entries
        assert ("branch", "helper-handler") not in branch_metrics.entries
        assert ("helper", "helper-handler") in helper_metrics.entries
        assert ("helper", "completed") in helper_metrics.entries

    def test_merged_chain_metrics_follow_parent_fallthrough(self):
        metrics = RecordingMetrics()
        fragment = (
            ChainBuilder()
            .use_metrics(metrics, "fragment")
            .use_when(lambda request: False, echo, "fragment-handler")
            .build()
        )
        chain = (
            ChainBuilder()
            .use(fragment)
            .use_when(lambda request: True, echo, "parent-handler")
            .build()
        )

        assert asyncio.run(chain.execute("a")) == "a"

        assert metrics.entries.count(("fragment", "parent-handler")) == 1
        assert metrics.entries.count(("fragment", "completed")) == 1

    def test_merged_chain_metrics_follow_parent_fallback(self):
        metrics = RecordingMetrics()
        fragment = (
            ChainBuilder()
            .use_metrics(metrics, "fragment")
            .use_when(lambda request: False, echo, "fragment-handler")
            .build()
        )
        chain = ChainBuilder().use(fragment).with_fallback(echo).build()

        assert asyncio.run(chain.execute("a")) == "a"

        assert metrics.entries.count(("fragment", "fallback")) == 1
        assert metrics.entries.count(("fragment", "completed")) == 1


class TestUnhandledSink:
    def test_failure_propagates(self):
        async def sink(request, token):
            raise RuntimeError("queue is down")

        chain = ChainBuilder().with_unhandled_sink(sink).with_fallback(echo).build()

        with pytest.raises(RuntimeError, match="queue is down"):
            asyncio.run(chain.execute("a"))

    def test_merged_fragment_reports_to_the_parent(self):
        log = []

        def sink(name):
            async def record(request, token):
                log.append(name)

            return record

        fragment = ChainBuilder().with_unhandled_sink(sink("fragment")).build()
        chain = ChainBuilder().use(fragment).with_unhandled_sink(sink("parent")).build()

        with pytest.raises(UnhandledRequestError):
            asyncio.run(chain.execute("a"))

        assert log == ["parent"]


class TestTimeout:
    def test_fast_handler(self):
        chain = ChainBuilder().use_timeout(60).with_fallback(fail_or_echo).build()

        assert asyncio.run(chain.execute("a")) == "a"
        with pytest.raises(RuntimeError, match="boom"):
            asyncio.run(chain.execute("fail"))

    def test_handler_suppressing_the_cancellation_is_abandoned(self):
        received = []

        async def stubborn(request, token):
            received.append(token)
            try:
                await asyncio.sleep(60)
            except asyncio.CancelledError as error:
                raise RuntimeError("too late") from error

        async def run():
            chain = ChainBuilder().use_timeout(0.01).with_fallback(stubborn).build()
            with pytest.raises(ChainTimeoutError) as error:
                await chain.execute("a")
            assert error.value.timeout == 0.01
            await asyncio.sleep(0.01)

        asyncio.run(run())

        assert received[0].is_cancellation_requested()

    def test_cancelling_the_caller_cancels_the_handler(self):
        cancelled = []

        async def slow(request, token):
            try:
                await asyncio.sleep(60)
            finally:
                cancelled.append(token.is_cancellation_requested())

        async def run():
            chain = ChainBuilder().use_timeout(60).with_fallback(slow).build()
            task = asyncio.ensure_future(chain.execute("a"))
            await asyncio.sleep(0.01)
            task.cancel()
            with pytest.raises(asyncio.CancelledError):
                await task
            await asyncio.sleep(0.01)

        asyncio.run(run())

        assert cancelled == [True]

    def test_token_is_linked_to_the_caller(self):
        parent = CancellationTokenSource()
        child = CancellationTokenSource(parent.token())

        assert not child.token().is_cancellation_requested()
        parent.cancel()
        assert child.token().is_cancellation_requested()


class TestRetry:
    def test_cancelled_token_stops_retrying(self):
        source = CancellationTokenSource()
        attempts = []

        async def cancel_and_fail(request, token):
            attempts.append(request)
            source.cancel()
            raise RuntimeError("boom")

        chain = ChainBuilder().use_retry().with_fallback(cancel_and_fail).build()

        with pytest.raises(RuntimeError, match="boom"):
            asyncio.run(chain.execute("a", source.token()))
        assert len(attempts) == 1

    def test_token_cancelled_during_the_delay(self):
        async def run():
            source = CancellationTokenSource()
            options = RetryOptions(base_delay=0.02, jitter=0)
            chain = ChainBuilder().use_retry(options).with_fallback(fail_or_echo).build()
            task = asyncio.ensure_future(chain.execute("fail", source.token()))
            await asyncio.sleep(0.005)
            source.cancel()
            with pytest.raises(asyncio.CancelledError):
                await task

        asyncio.run(run())

    @pytest.mark.parametrize(
        "options",
        [
            {"max_attempts": 0},
            {"base_delay": -1},
            {"max_delay": -1},
            {"backoff_factor": 0.5},
            {"jitter": 1.1},
        ],
    )
    def test_options_out_of_range(self, options):
        with pytest.raises(ValueError):
            RetryOptions(**options)

    def test_delay(self):
        with pytest.raises(ValueError):
            RetryOptions().get_delay(0)
        assert RetryOptions(jitter=0).get_delay(5000) == 30
        assert RetryOptions(base_delay=0).get_delay(5000) == 0


class TestCircuitBreaker:
    def setup_method(self):
        self.now = 0.0

    def create(self, failure_threshold=1):
        breaker = CircuitBreaker(failure_threshold, 10, lambda: self.now)
        chain = ChainBuilder().use_circuit_breaker(breaker).with_fallback(fail_or_echo).build()
        return breaker, chain

    @staticmethod
    def fail(chain):
        with pytest.raises(RuntimeError, match="boom"):
            asyncio.run(chain.execute("fail"))

    def test_closes_after_a_successful_probe(self):
        breaker, chain = self.create()
        self.fail(chain)
        assert breaker.state is CircuitState.OPEN

        self.now = 10
        assert breaker.state is CircuitState.HALF_OPEN
        assert asyncio.run(chain.execute("a")) == "a"
        assert breaker.state is CircuitState.CLOSED

    def test_opens_again_after_a_failed_probe(self):
        breaker, chain = self.create(2)
        self.fail(chain)
        self.fail(chain)
        self.now = 10
        self.fail(chain)

        assert breaker.state is CircuitState.OPEN
        with pytest.raises(CircuitOpenError):
            asyncio.run(chain.execute("a"))

    def test_success_resets_the_consecutive_failures(self):
        breaker, chain = self.create(2)
        self.fail(chain)
        asyncio.run(chain.execute("a"))
        self.fail(chain)

        assert breaker.state is CircuitState.CLOSED

    def test_single_probe_is_released_on_cancellation(self):
        async def slow(request, token):
            await asyncio.sleep(60)

        breaker, failing = self.create()
        self.fail(failing)
        self.now = 10

        async def run():
            chain = ChainBuilder().use_circuit_breaker(breaker).with_fallback(slow).build()
            probe = asyncio.ensure_future(chain.execute("a"))
            await asyncio.sleep(0)
            with pytest.raises(CircuitOpenError):
                await chain.execute("b")
            probe.cancel()
            with pytest.raises(asyncio.CancelledError):
                await probe

        asyncio.run(run())

        assert breaker.state is CircuitState.HALF_OPEN
        assert asyncio.run(failing.execute("a")) == "a"

    def test_ignores_requests_started_before_a_transition(self):
        breaker, failing = self.create()

        async def run():
            release = asyncio.Event()

            async def wait(request, token):
                await release.wait()
                return request

            chain = ChainBuilder().use_circuit_breaker(breaker).with_fallback(wait).build()
            slow = asyncio.ensure_future(chain.execute("late"))
            await asyncio.sleep(0)
            with pytest.raises(RuntimeError):
                await failing.execute("fail")
            release.set()
            assert await slow == "late"

        asyncio.run(run())

        assert breaker.state is CircuitState.OPEN

    def test_arguments_out_of_range(self):
        with pytest.raises(ValueError):
            CircuitBreaker(0, 1)
        with pytest.raises(ValueError):
            CircuitBreaker(1, 0)


class TestNotifications:
    def test_parallel_handlers_run_concurrently(self):
        async def run():
            arrived = []
            both = asyncio.Event()

            async def meet(notification, token):
                arrived.append(notification)
                if len(arrived) == 2:
                    both.set()
                await both.wait()

            publisher = NotificationPublisher([meet, meet], PublishStrategy.PARALLEL)
            await asyncio.wait_for(publisher.publish("a"), 10)

        asyncio.run(run())

    @pytest.mark.parametrize(
        "strategy", [PublishStrategy.PARALLEL, PublishStrategy.SEQUENTIAL_CONTINUE_ON_ERROR]
    )
    def test_cancellation_takes_precedence(self, strategy):
        source = CancellationTokenSource()

        async def cancel_and_fail(notification, token):
            source.cancel()
            raise RuntimeError("boom")

        publisher = NotificationPublisher([cancel_and_fail], strategy)

        with pytest.raises(asyncio.CancelledError):
            asyncio.run(publisher.publish("a", source.token()))

    def test_cancelled_handler_of_a_parallel_publication(self):
        async def cancel(notification, token):
            raise asyncio.CancelledError()

        publisher = NotificationPublisher([cancel], PublishStrategy.PARALLEL)

        with pytest.raises(asyncio.CancelledError):
            asyncio.run(publisher.publish("a"))


class TestStreaming:
    def test_closing_stream_closes_the_generator(self):
        closed = []

        async def items():
            try:
                yield 1
                yield 2
            finally:
                closed.append(True)

        async def handler(request, token):
            return items()

        async def run():
            chain = ChainBuilder().with_fallback(handler).build()
            result = stream(chain, None)
            assert await result.__anext__() == 1
            await result.aclose()

        asyncio.run(run())
        assert closed == [True]

    def test_empty_stream(self):
        async def empty():
            if False:
                yield None

        async def handler(request, token):
            return empty()

        async def run():
            chain = ChainBuilder().use_when(lambda request: True, handler).build()
            assert [item async for item in stream(chain, None)] == []

        asyncio.run(run())

    def test_yields_the_items_and_closes_the_generator(self):
        closed = []

        async def count(limit):
            try:
                for item in range(limit):
                    yield item
            finally:
                closed.append(limit)

        async def handler(request, token):
            return count(request)

        async def run():
            source = CancellationTokenSource()
            chain = ChainBuilder().use_when(lambda request: request > 0, handler).build()
            assert [item async for item in stream(chain, 3)] == [0, 1, 2]

            received = []
            with pytest.raises(asyncio.CancelledError):
                async for item in stream(chain, 5, source.token()):
                    received.append(item)
                    source.cancel()
            assert received == [0]

            with pytest.raises(UnhandledRequestError):
                await stream(chain, 0).__anext__()

        asyncio.run(run())

        assert closed == [3, 5]

    def test_iterable_without_aclose(self):
        class Items:
            def __init__(self):
                self.remaining = 1

            def __aiter__(self):
                return self

            async def __anext__(self):
                if self.remaining == 0:
                    raise StopAsyncIteration
                self.remaining -= 1
                return "item"

        async def handler(request, token):
            return Items()

        async def run():
            chain = ChainBuilder().with_fallback(handler).build()
            return [item async for item in stream(chain, "a")]

        assert asyncio.run(run()) == ["item"]


class TestRegistry:
    LARGE = HandlerRegistration(
        f"{handlers.__name__}.LargeOrderHandler", 10, handlers.LargeOrderHandler
    )

    def test_scan_finds_the_declared_handlers_of_the_chain(self):
        registry = HandlerRegistry().scan(handlers, "orders")

        small, large = registry.registrations
        assert (small.name, small.order) == ("small", -1)
        assert large == self.LARGE

    def test_scan_twice_reports_the_duplicate(self):
        registry = HandlerRegistry().scan(handlers, "orders")

        with pytest.raises(DuplicateHandlerError) as error:
            registry.scan(handlers, "orders")
        assert error.value.name == self.LARGE.name

    def test_apply_to_resolves_the_classes(self):
        registry = HandlerRegistry().scan(handlers, "orders")
        small_type = registry.registrations[0].handler_type
        container = {
            handlers.LargeOrderHandler: handlers.LargeOrderHandler(),
            small_type: small_type("resolved"),
        }

        async def run():
            created = registry.apply_to(ChainBuilder()).build()
            resolved = registry.apply_to(ChainBuilder(), container.__getitem__).build()
            return [
                await created.execute(1),
                await created.execute(500),
                await resolved.execute(1),
            ]

        assert asyncio.run(run()) == ["small", "large", "resolved"]


def test_invalid_arguments():
    builder = ChainBuilder()
    metrics = RecordingMetrics()

    for action in (
        lambda: builder.use_metrics(None),
        lambda: builder.use_metrics(metrics, None),
        lambda: builder.use_validation(None),
        lambda: builder.use_validation([None]),
        lambda: builder.use_circuit_breaker(None),
        lambda: builder.with_unhandled_sink(None),
        lambda: NotificationPublisher([None]),
        lambda: HandlerRegistry().add("name", None),
    ):
        with pytest.raises(TypeError):
            action()

    with pytest.raises(ValueError):
        builder.use_timeout(0)
    with pytest.raises(ValueError):
        HandlerRegistry().add("", echo)
    assert builder.build().count == 0
