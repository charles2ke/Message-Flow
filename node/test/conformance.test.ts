import { describe, it } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import {
  ChainBuilder,
  ChainTimeoutError,
  CircuitBreaker,
  CircuitOpenError,
  createChain,
  describeChain,
  HandlerRegistry,
  NotificationPublisher,
  RequestValidationError,
  RetryOptions,
  toMermaid,
  UnhandledRequestError,
  type ChainMetrics,
  type NextHandler,
} from '../src/index.js';

// Runs the scenarios shared by every port of the library. The tests are compiled to dist-test/test.
const document = JSON.parse(
  readFileSync(
    new URL('../../../conformance/scenarios.json', import.meta.url),
    'utf8'
  )
);

type Builder = ChainBuilder<string, string>;

class Log implements ChainMetrics {
  trace: string[] = [];
  unhandled: string[] = [];
  metrics: string[] = [];

  clear(): void {
    this.trace = [];
    this.unhandled = [];
    this.metrics = [];
  }

  recordRequest(chainName: string, outcome: string, durationMs: number): void {
    assert.ok(durationMs >= 0);
    this.metrics.push(`${chainName}:request:${outcome}`);
  }

  recordHandled(chainName: string, handlerName: string): void {
    this.metrics.push(`${chainName}:handled:${handlerName}`);
  }
}

const accepts = (prefix: string) => (request: string) =>
  request.startsWith(prefix);

const plainHandler =
  (step: any, log: Log) =>
  async (request: string, next: NextHandler<string, string>, token: any) => {
    log.trace.push(step.name);
    return accepts(step.accepts)(request)
      ? step.response
      : next(request, token);
  };

function configure(builder: Builder, chain: any, log: Log): Builder {
  for (const step of chain.steps) {
    addStep(builder, step, log);
  }

  if (chain.unhandledSink !== undefined) {
    builder.withUnhandledSink(async (request) => {
      log.unhandled.push(request);
    });
  }
  if (chain.fallback !== undefined) {
    builder.withFallback(async () => chain.fallback);
  }
  return builder;
}

function addStep(builder: Builder, step: any, log: Log): void {
  switch (step.type) {
    case 'handler':
      builder.use(plainHandler(step, log), step.name);
      break;
    case 'when':
      builder.useWhen(
        accepts(step.accepts),
        async () => {
          log.trace.push(step.name);
          return step.response;
        },
        step.name
      );
      break;
    case 'middleware':
      builder.use(async (request, next, token) => {
        log.trace.push(step.name);
        return step.prefix + (await next(request, token));
      }, step.name);
      break;
    case 'branch':
      builder.useBranch(
        accepts(step.accepts),
        (branch) => configure(branch, step.chain, log),
        step.name
      );
      break;
    case 'merge':
      builder.use(configure(createChain(), step.chain, log).build());
      break;
    case 'flaky': {
      let failures = step.failures;
      builder.use(async () => {
        log.trace.push(step.name);
        if (failures-- > 0) {
          throw new Error(step.name);
        }
        return step.response;
      }, step.name);
      break;
    }
    case 'hang':
      builder.use(() => {
        log.trace.push(step.name);
        return new Promise<string>(() => {});
      }, step.name);
      break;
    case 'validation':
      builder.useValidation(
        step.rules.map((rule: any) => async (request: string) =>
          request.includes(rule.forbids)
            ? [{ field: rule.field, message: rule.message }]
            : []
        ),
        step.onInvalid === undefined ? undefined : () => step.onInvalid
      );
      break;
    case 'retry':
      builder.useRetry(
        new RetryOptions({ maxAttempts: step.maxAttempts, baseDelay: 0 })
      );
      break;
    case 'timeout':
      builder.useTimeout(step.milliseconds);
      break;
    case 'circuitBreaker':
      builder.useCircuitBreaker(
        new CircuitBreaker(step.failureThreshold, 3_600_000)
      );
      break;
    case 'metrics':
      builder.useMetrics(log, step.name);
      break;
    case 'registry': {
      const registry = new HandlerRegistry<string, string>();
      for (const handler of step.handlers) {
        registry.add(
          handler.name,
          plainHandler(handler, log),
          handler.order,
          handler.when === undefined ? undefined : accepts(handler.when)
        );
      }
      registry.applyTo(builder);
      break;
    }
    default:
      throw new Error(`Unknown step '${step.type}'.`);
  }
}

function errorName(error: unknown): string | undefined {
  if (error === undefined) return undefined;
  if (error instanceof UnhandledRequestError) return 'unhandled';
  if (error instanceof RequestValidationError) return 'validation';
  if (error instanceof ChainTimeoutError) return 'timeout';
  if (error instanceof CircuitOpenError) return 'circuitOpen';
  return 'failure';
}

describe('Conformance: chains', () => {
  for (const scenario of document.scenarios) {
    it(scenario.name, async () => {
      const log = new Log();
      const chain = configure(createChain(), scenario.chain, log).build();

      for (const request of scenario.requests) {
        log.clear();
        let response: string | undefined;
        let failure: unknown;
        try {
          response = await chain.execute(request.input);
        } catch (error: unknown) {
          failure = error;
        }

        assert.equal(errorName(failure), request.error);
        assert.equal(response, request.response);
        for (const key of ['trace', 'unhandled', 'metrics'] as const) {
          if (request[key] !== undefined) {
            assert.deepEqual(log[key], request[key]);
          }
        }
        if (request.errors !== undefined) {
          assert.ok(failure instanceof RequestValidationError);
          assert.deepEqual(failure.errors, request.errors);
        }
      }

      if (scenario.composition !== undefined) {
        assert.deepEqual(
          JSON.parse(JSON.stringify(describeChain(chain))),
          scenario.composition
        );
      }
      if (scenario.mermaid !== undefined) {
        assert.equal(toMermaid(describeChain(chain)), scenario.mermaid);
      }
    });
  }
});

describe('Conformance: notifications', () => {
  for (const scenario of document.notifications) {
    it(scenario.name, async () => {
      const trace: string[] = [];
      const publisher = new NotificationPublisher<string>(
        scenario.handlers.map((handler: any) => async () => {
          trace.push(handler.name);
          if (handler.fails) {
            throw new Error(handler.name);
          }
        }),
        scenario.strategy
      );

      let failures: string[] = [];
      try {
        await publisher.publish('message');
      } catch (error: unknown) {
        const errors = error instanceof AggregateError ? error.errors : [error];
        failures = errors.map((failure) => failure.message);
      }

      assert.deepEqual(failures, scenario.failures);
      assert.deepEqual(trace, scenario.trace);
      assert.equal(publisher.count, scenario.handlers.length);
    });
  }
});

describe('Conformance: retry delays', () => {
  document.retryDelays.forEach((scenario: any, index: number) => {
    it(`backoff ${index + 1}`, () => {
      const { delays, random, ...options } = scenario;
      const retry = new RetryOptions({ ...options, random: () => random });

      assert.deepEqual(
        delays.map((_: number, attempt: number) => retry.getDelay(attempt + 1)),
        delays
      );
    });
  });
});
