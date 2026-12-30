"""Runs the scenarios shared by every port of the library."""

import asyncio
import json
from pathlib import Path

import pytest

from messageflow import (
    ChainBuilder,
    ChainMetrics,
    ChainTimeoutError,
    CircuitBreaker,
    CircuitOpenError,
    HandlerRegistry,
    NotificationPublisher,
    PublishError,
    PublishStrategy,
    RequestValidationError,
    RetryOptions,
    UnhandledRequestError,
    ValidationError,
)

DOCUMENT = json.loads(
    (Path(__file__).parents[2] / "conformance" / "scenarios.json").read_text(encoding="utf-8")
)

ERRORS = {
    UnhandledRequestError: "unhandled",
    RequestValidationError: "validation",
    ChainTimeoutError: "timeout",
    CircuitOpenError: "circuitOpen",
}


def named(section):
    """Parametrize a test with the scenarios of a section."""
    return pytest.mark.parametrize(
        "scenario", DOCUMENT[section], ids=[scenario["name"] for scenario in DOCUMENT[section]]
    )


class Log(ChainMetrics):
    """Records what a request triggered."""

    def __init__(self):
        self.clear()

    def clear(self):
        self.trace = []
        self.unhandled = []
        self.metrics = []

    def record_request(self, chain_name, outcome, duration):
        assert duration >= 0
        self.metrics.append(f"{chain_name}:request:{outcome}")

    def record_handled(self, chain_name, handler_name):
        self.metrics.append(f"{chain_name}:handled:{handler_name}")


def accepts(prefix):
    return lambda request: request.startswith(prefix)


def plain_handler(step, log):
    async def handler(request, next_handler, token):
        log.trace.append(step["name"])
        if request.startswith(step["accepts"]):
            return step["response"]
        return await next_handler(request, token)

    return handler


def configure(builder, chain, log):
    for step in chain["steps"]:
        STEPS[step["type"]](builder, step, log)

    if "unhandledSink" in chain:

        async def sink(request, token):
            log.unhandled.append(request)

        builder.with_unhandled_sink(sink)

    if "fallback" in chain:

        async def fallback(request, token):
            return chain["fallback"]

        builder.with_fallback(fallback)
    return builder


def add_when(builder, step, log):
    async def handler(request, token):
        log.trace.append(step["name"])
        return step["response"]

    builder.use_when(accepts(step["accepts"]), handler, step["name"])


def add_middleware(builder, step, log):
    async def handler(request, next_handler, token):
        log.trace.append(step["name"])
        return step["prefix"] + await next_handler(request, token)

    builder.use(handler, step["name"])


def add_flaky(builder, step, log):
    remaining = [step["failures"]]

    async def handler(request, next_handler, token):
        log.trace.append(step["name"])
        remaining[0] -= 1
        if remaining[0] >= 0:
            raise RuntimeError(step["name"])
        return step["response"]

    builder.use(handler, step["name"])


def add_hang(builder, step, log):
    async def handler(request, next_handler, token):
        log.trace.append(step["name"])
        await asyncio.sleep(3600)

    builder.use(handler, step["name"])


def add_validation(builder, step, log):
    def validator(rule):
        async def validate(request, token):
            if rule["forbids"] in request:
                return [ValidationError(rule["field"], rule["message"])]
            return []

        return validate

    on_invalid = (lambda request, errors: step["onInvalid"]) if "onInvalid" in step else None
    builder.use_validation([validator(rule) for rule in step["rules"]], on_invalid)


def add_registry(builder, step, log):
    registry = HandlerRegistry()
    for handler in step["handlers"]:
        when = accepts(handler["when"]) if "when" in handler else None
        registry.add(handler["name"], plain_handler(handler, log), handler["order"], when)
    registry.apply_to(builder)


STEPS = {
    "handler": lambda builder, step, log: builder.use(plain_handler(step, log), step["name"]),
    "when": add_when,
    "middleware": add_middleware,
    "branch": lambda builder, step, log: builder.use_branch(
        accepts(step["accepts"]),
        lambda branch: configure(branch, step["chain"], log),
        step["name"],
    ),
    "merge": lambda builder, step, log: builder.use(
        configure(ChainBuilder(), step["chain"], log).build()
    ),
    "flaky": add_flaky,
    "hang": add_hang,
    "validation": add_validation,
    "retry": lambda builder, step, log: builder.use_retry(
        RetryOptions(max_attempts=step["maxAttempts"], base_delay=0)
    ),
    "timeout": lambda builder, step, log: builder.use_timeout(step["milliseconds"] / 1000),
    "circuitBreaker": lambda builder, step, log: builder.use_circuit_breaker(
        CircuitBreaker(step["failureThreshold"], 3600)
    ),
    "metrics": lambda builder, step, log: builder.use_metrics(log, step["name"]),
    "registry": add_registry,
}


@named("scenarios")
def test_chain(scenario):
    async def run():
        log = Log()
        chain = configure(ChainBuilder(), scenario["chain"], log).build()

        for request in scenario["requests"]:
            log.clear()
            response = failure = None
            try:
                response = await chain.execute(request["input"])
            except Exception as exception:
                failure = exception

            error = ERRORS.get(type(failure), "failure") if failure else None
            assert (response, error) == (request.get("response"), request.get("error"))
            for key in ("trace", "unhandled", "metrics"):
                if key in request:
                    assert getattr(log, key) == request[key]
            if "errors" in request:
                assert [vars(error) for error in failure.errors] == request["errors"]

        if "composition" in scenario:
            assert json.loads(chain.describe().to_json()) == scenario["composition"]
        if "mermaid" in scenario:
            assert chain.describe().to_mermaid() == scenario["mermaid"]

    asyncio.run(run())


@named("notifications")
def test_notification(scenario):
    trace = []

    def handler(spec):
        async def handle(notification, token):
            trace.append(spec["name"])
            if spec.get("fails"):
                raise RuntimeError(spec["name"])

        return handle

    publisher = NotificationPublisher(
        [handler(spec) for spec in scenario["handlers"]], PublishStrategy(scenario["strategy"])
    )

    failures = []
    try:
        asyncio.run(publisher.publish("message"))
    except PublishError as error:
        failures = [str(failure) for failure in error.errors]
    except RuntimeError as error:
        failures = [str(error)]

    assert failures == scenario["failures"]
    assert trace == scenario["trace"]
    assert publisher.count == len(scenario["handlers"])


@pytest.mark.parametrize("scenario", DOCUMENT["retryDelays"])
def test_retry_delays(scenario):
    options = RetryOptions(
        base_delay=scenario["baseDelay"],
        max_delay=scenario["maxDelay"],
        backoff_factor=scenario["backoffFactor"],
        jitter=scenario["jitter"],
        random=lambda: scenario["random"],
    )

    delays = [options.get_delay(attempt + 1) for attempt in range(len(scenario["delays"]))]

    assert delays == scenario["delays"]
