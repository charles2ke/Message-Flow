import { describe, it } from 'node:test';
import assert from 'node:assert/strict';
import { setTimeout as sleep } from 'node:timers/promises';
import {
  CancellationToken,
  CancellationTokenSource,
  ChainTimeoutError,
  CircuitBreaker,
  CircuitOpenError,
  createChain,
  defineHandler,
  describeChain,
  DuplicateHandlerError,
  HandlerBase,
  HandlerRegistry,
  NotificationPublisher,
  RetryOptions,
  streamChain,
  toMermaid,
  UnhandledRequestError,
  type Chain,
  type ChainMetrics,
  type Handler,
  type NextHandler,
} from '../src/index.js';

class RecordingMetrics implements ChainMetrics {
  readonly entries: string[] = [];

  recordRequest(chainName: string, outcome: string): void {
    this.entries.push(`${chainName}:${outcome}`);
  }

  recordHandled(chainName: string, handlerName: string): void {
    this.entries.push(`${chainName}:${handlerName}`);
  }
}

class CustomChain implements Chain<string, string> {
  readonly count = 1;

  async execute(request: string): Promise<string> {
    return request;
  }
}

class SmallOrderHandler extends HandlerBase<number, string> {
  constructor(private readonly response = 'small') {
    super();
  }

  protected canHandle(request: number): boolean {
    return request < 100;
  }

  protected async process(): Promise<string> {
    return this.response;
  }
}

const echo = async (request: string) => request;

const failOrEcho = async (request: string) => {
  if (request === 'fail') {
    throw new Error('boom');
  }
  return request;
};

const isCancelled = { name: 'CancellationError' };

describe('Introspection', () => {
  it('names the steps after their class or function', () => {
    async function audit(
      request: string,
      next: NextHandler<string, string>,
      token: CancellationToken
    ) {
      return next(request, token);
    }

    const chain = createChain<string, string>()
      .use({ handle: (request, next, token) => next(request, token) })
      .use(audit)
      .use((request, next, token) => next(request, token))
      .useWhen(() => true, echo)
      .useBranch(
        () => true,
        () => {}
      )
      .use(new CustomChain())
      .build();
    const node = describeChain(chain);

    assert.deepEqual(
      node.children.map((child) => child.name),
      ['inline', 'audit', 'inline', 'when', 'branch', 'CustomChain']
    );
    assert.ok(!toMermaid(node).includes('unhandled'));
  });

  it('describes a custom chain as external', () => {
    assert.deepEqual(describeChain(new CustomChain()), {
      name: 'CustomChain',
      kind: 'external',
      hasFallback: false,
      children: [],
    });
  });
});

describe('Metrics', () => {
  it('nested metrics observe the same handler', async () => {
    const metrics = new RecordingMetrics();
    const chain = createChain<string, string>()
      .useMetrics(metrics, 'outer')
      .useMetrics(metrics, 'inner')
      .withFallback(echo)
      .build();

    await chain.execute('a');

    assert.deepEqual(metrics.entries, [
      'outer:fallback',
      'inner:fallback',
      'inner:completed',
      'outer:completed',
    ]);
  });

  it('records cancelled requests', async () => {
    const metrics = new RecordingMetrics();
    const source = new CancellationTokenSource();
    source.cancel();
    const chain = createChain<string, string>()
      .useMetrics(metrics)
      .withFallback(async (_request, token) => {
        token.throwIfCancellationRequested();
        return '';
      })
      .build();

    await assert.rejects(chain.execute('a', source.token()), isCancelled);

    assert.deepEqual(metrics.entries, ['MessageFlow:cancelled']);
  });

  it('attributes parent responses to metrics inside a matched branch', async () => {
    const metrics = new RecordingMetrics();
    const chain = createChain<string, string>()
      .useBranch(
        (request) => request.startsWith('branch-'),
        (branch) => branch.useMetrics(metrics, 'branch')
      )
      .useWhen(
        (request) => request === 'branch-handler',
        async () => 'parent-handler-response',
        'parent-handler'
      )
      .withFallback(async (request) => `fallback:${request}`)
      .build();

    assert.equal(await chain.execute('branch-handler'), 'parent-handler-response');
    assert.equal(await chain.execute('branch-fallback'), 'fallback:branch-fallback');
    assert.equal(await chain.execute('other'), 'fallback:other');

    assert.deepEqual(metrics.entries, [
      'branch:parent-handler',
      'branch:completed',
      'branch:fallback',
      'branch:completed',
    ]);
  });

  it('attributes parent responses to metrics inside merged builder and chain fragments', async () => {
    for (const built of [false, true]) {
      const metrics = new RecordingMetrics();
      const fragment = createChain<string, string>().useMetrics(
        metrics,
        built ? 'built-fragment' : 'builder-fragment'
      );
      const parent = createChain<string, string>()
        .use(built ? fragment.build() : fragment)
        .useWhen(
          (request) => request === 'parent-handler',
          async () => 'parent-handler-response',
          'parent-handler'
        )
        .withFallback(async (request) => `fallback:${request}`)
        .build();

      assert.equal(
        await parent.execute('parent-handler'),
        'parent-handler-response'
      );
      assert.equal(await parent.execute('parent-fallback'), 'fallback:parent-fallback');

      assert.deepEqual(metrics.entries, [
        `${built ? 'built-fragment' : 'builder-fragment'}:parent-handler`,
        `${built ? 'built-fragment' : 'builder-fragment'}:completed`,
        `${built ? 'built-fragment' : 'builder-fragment'}:fallback`,
        `${built ? 'built-fragment' : 'builder-fragment'}:completed`,
      ]);
    }
  });
});

describe('Unhandled sink', () => {
  it('propagates its failure', async () => {
    const chain = createChain<string, string>()
      .withUnhandledSink(async () => {
        throw new Error('queue is down');
      })
      .withFallback(echo)
      .build();

    await assert.rejects(chain.execute('a'), { message: 'queue is down' });
  });

  it('of the parent receives the requests of a merged fragment', async () => {
    const log: string[] = [];
    const fragment = createChain<string, string>().withUnhandledSink(
      async () => void log.push('fragment')
    );
    const chain = createChain<string, string>()
      .use(fragment)
      .withUnhandledSink(async () => void log.push('parent'))
      .build();

    await assert.rejects(chain.execute('a'), UnhandledRequestError);

    assert.deepEqual(log, ['parent']);
  });
});

describe('Timeout', () => {
  it('does not change the outcome of a fast handler', async () => {
    const chain = createChain<string, string>()
      .useTimeout(60_000)
      .withFallback(failOrEcho)
      .build();

    assert.equal(await chain.execute('a'), 'a');
    await assert.rejects(chain.execute('fail'), { message: 'boom' });
  });

  it('cancels the token and discards the outcome of the handler', async () => {
    let received = CancellationToken.none();
    const chain = createChain<string, string>()
      .useTimeout(5)
      .withFallback(async (_request, token) => {
        received = token;
        await sleep(20);
        throw new Error('too late');
      })
      .build();

    await assert.rejects(
      chain.execute('a'),
      (error) => error instanceof ChainTimeoutError && error.timeoutMs === 5
    );
    assert.ok(received.isCancellationRequested());

    // An unobserved rejection would fail the test run
    await sleep(30);
  });

  it('links the token to the one of the caller', async () => {
    const source = new CancellationTokenSource();
    const chain = createChain<string, string>()
      .useTimeout(60_000)
      .withFallback(async (_request, token) => {
        assert.ok(!token.isCancellationRequested());
        source.cancel();
        token.throwIfCancellationRequested();
        return '';
      })
      .build();

    await assert.rejects(chain.execute('a', source.token()), isCancelled);
  });
});

describe('Retry', () => {
  it('stops once the token is cancelled', async () => {
    const source = new CancellationTokenSource();
    let attempts = 0;
    const chain = createChain<string, string>()
      .useRetry()
      .withFallback(async () => {
        attempts++;
        source.cancel();
        throw new Error('boom');
      })
      .build();

    await assert.rejects(chain.execute('a', source.token()), {
      message: 'boom',
    });
    assert.equal(attempts, 1);
  });

  it('notices a token cancelled during the delay', async () => {
    const source = new CancellationTokenSource();
    const chain = createChain<string, string>()
      .useRetry(new RetryOptions({ baseDelay: 10 }))
      .withFallback(failOrEcho)
      .build();

    const execution = chain.execute('fail', source.token());
    setImmediate(() => source.cancel());

    await assert.rejects(execution, isCancelled);
  });

  it('validates its options', () => {
    for (const options of [
      { maxAttempts: 0 },
      { baseDelay: -1 },
      { maxDelay: -1 },
      { maxDelay: 2 ** 31 },
      { backoffFactor: 0.5 },
      { jitter: 1.1 },
    ]) {
      assert.throws(() => new RetryOptions(options), RangeError);
    }
    assert.throws(() => new RetryOptions().getDelay(0), RangeError);
    assert.equal(new RetryOptions({ jitter: 0 }).getDelay(5000), 30_000);
  });

  it('keeps defaults for options explicitly set to undefined', () => {
    const options = new RetryOptions({
      maxAttempts: undefined,
      baseDelay: undefined,
      maxDelay: undefined,
      backoffFactor: undefined,
      jitter: undefined,
      shouldRetry: undefined,
      random: undefined,
    });

    assert.equal(options.maxAttempts, 3);
    assert.equal(options.baseDelay, 200);
    assert.equal(options.maxDelay, 30_000);
    assert.equal(options.backoffFactor, 2);
    assert.equal(options.jitter, 0.5);
    assert.equal(options.shouldRetry(new Error('failure')), true);
    assert.equal(options.random, Math.random);
  });
});

describe('Circuit breaker', () => {
  function create(failureThreshold = 1) {
    const time = { now: 0 };
    const breaker = new CircuitBreaker(failureThreshold, 10, () => time.now);
    const chain = createChain<string, string>()
      .useCircuitBreaker(breaker)
      .withFallback(failOrEcho)
      .build();
    const fail = () => assert.rejects(chain.execute('fail'), { message: 'boom' });
    return { time, breaker, chain, fail };
  }

  it('closes after a successful probe', async () => {
    const { time, breaker, chain, fail } = create();
    await fail();
    assert.equal(breaker.state, 'open');

    time.now = 10;
    assert.equal(breaker.state, 'halfOpen');
    assert.equal(await chain.execute('a'), 'a');
    assert.equal(breaker.state, 'closed');
  });

  it('opens again after a failed probe', async () => {
    const { time, breaker, chain, fail } = create(2);
    await fail();
    await fail();
    time.now = 10;
    await fail();

    assert.equal(breaker.state, 'open');
    await assert.rejects(chain.execute('a'), CircuitOpenError);
  });

  it('counts consecutive failures only', async () => {
    const { breaker, chain, fail } = create(2);
    await fail();
    await chain.execute('a');
    await fail();

    assert.equal(breaker.state, 'closed');
  });

  it('executes a single probe, released when it is cancelled', async () => {
    const { time, breaker, chain, fail } = create();
    await fail();
    time.now = 10;

    const source = new CancellationTokenSource();
    const slow = createChain<string, string>()
      .useCircuitBreaker(breaker)
      .withFallback(async (request, token) => {
        await sleep(1);
        token.throwIfCancellationRequested();
        return request;
      })
      .build();
    const probe = slow.execute('a', source.token());

    await assert.rejects(chain.execute('b'), CircuitOpenError);
    source.cancel();
    await assert.rejects(probe, isCancelled);

    assert.equal(breaker.state, 'halfOpen');
    assert.equal(await chain.execute('a'), 'a');
  });

  it('ignores requests started before a transition', async () => {
    const { breaker, fail } = create();
    const slow = createChain<string, string>()
      .useCircuitBreaker(breaker)
      .withFallback(async (request) => {
        await sleep(1);
        return failOrEcho(request);
      })
      .build();
    const late = [slow.execute('late'), slow.execute('fail')];
    await fail();

    assert.equal((await Promise.allSettled(late))[0].status, 'fulfilled');
    assert.equal(breaker.state, 'open');
  });
});

describe('Notifications', () => {
  it('runs parallel handlers concurrently', async () => {
    let arrived = 0;
    let release = () => {};
    const both = new Promise<void>((resolve) => {
      release = resolve;
    });
    const meet = () => {
      if (++arrived === 2) {
        release();
      }
      return both;
    };

    await new NotificationPublisher([meet, meet], 'parallel').publish('a');

    assert.equal(arrived, 2);
  });

  it('gives precedence to the cancellation', async () => {
    for (const strategy of [
      'sequential',
      'parallel',
      'sequentialContinueOnError',
    ] as const) {
      const source = new CancellationTokenSource();
      const publisher = new NotificationPublisher<string>(
        [
          async () => {
            source.cancel();
            throw new Error('boom');
          },
        ],
        strategy
      );

      await assert.rejects(publisher.publish('a', source.token()), isCancelled);
    }
  });
});

describe('Responses', () => {
  it('can be omitted', async () => {
    const received: string[] = [];
    const chain = createChain<string, void>()
      .withFallback(async (request) => void received.push(request))
      .build();

    assert.equal(await chain.execute('a'), undefined);
    assert.deepEqual(received, ['a']);
  });

  it('can be streamed', async () => {
    const closed: number[] = [];
    async function* count(limit: number) {
      try {
        for (let i = 0; i < limit; i++) {
          yield i;
        }
      } finally {
        closed.push(limit);
      }
    }
    const chain = createChain<number, AsyncIterable<number>>()
      .useWhen(
        (request) => request > 0,
        async (request) => count(request)
      )
      .build();

    const items: number[] = [];
    for await (const item of streamChain(chain, 3)) {
      items.push(item);
    }
    assert.deepEqual(items, [0, 1, 2]);

    const source = new CancellationTokenSource();
    const cancelled = streamChain(chain, 5, source.token());
    await cancelled.next();
    source.cancel();
    await assert.rejects(cancelled.next(), isCancelled);

    await assert.rejects(streamChain(chain, 0).next(), UnhandledRequestError);
    assert.deepEqual(closed, [3, 5]);
  });
});

describe('Handler registry', () => {
  const large = defineHandler(
    { order: 10, chain: 'orders' },
    async function largeOrder(
      request: number,
      next: NextHandler<number, string>,
      token: CancellationToken
    ) {
      return request >= 100 ? 'large' : next(request, token);
    }
  );
  const orders = {
    large,
    alias: large,
    Small: defineHandler(
      { name: 'small', order: -1, chain: 'orders' },
      class extends SmallOrderHandler {}
    ),
    Other: defineHandler({}, class Other extends SmallOrderHandler {}),
    // Inherits from a declared handler but is not declared itself
    Undeclared: class extends SmallOrderHandler {},
    constant: 42,
    nothing: null,
  };

  class ObjectHandler implements Handler<number, string> {
    handle(): Promise<string> {
      return Promise.resolve('object-handler');
    }
  }

  it('scans the declared handlers of a chain', () => {
    const registry = new HandlerRegistry<number, string>().scan(orders, 'orders');

    assert.deepEqual(registry.registrations, [
      { name: 'small', order: -1, handlerType: orders.Small },
      { name: 'largeOrder', order: 10, handlerType: null },
    ]);
    assert.throws(
      () => registry.scan(orders, 'orders'),
      (error) =>
        error instanceof DuplicateHandlerError &&
        error.handlerName === 'largeOrder'
    );
    assert.deepEqual(
      new HandlerRegistry<number, string>()
        .scan(orders)
        .registrations.map(({ name }) => name),
      ['Other']
    );
  });

  it('resolves the classes when it is applied', async () => {
    const registry = new HandlerRegistry<number, string>().scan(orders, 'orders');

    const created = registry.applyTo(createChain()).build();
    const resolved = registry
      .applyTo(createChain(), (type) => new type('resolved'))
      .build();

    assert.equal(await created.execute(1), 'small');
    assert.equal(await created.execute(500), 'large');
    assert.equal(await resolved.execute(1), 'resolved');
  });

  it('defaults object handler names to their constructor name', async () => {
    const handler = defineHandler({}, new ObjectHandler());
    const registry = new HandlerRegistry<number, string>().scan({ handler });

    assert.deepEqual(registry.registrations, [
      { name: 'ObjectHandler', order: 0, handlerType: null },
    ]);
    assert.equal(
      await registry.applyTo(createChain()).build().execute(1),
      'object-handler'
    );
  });
});

describe('Invalid arguments', () => {
  const missing = null as any;

  it('are rejected', () => {
    const builder = createChain<string, string>();

    for (const action of [
      () => builder.useMetrics(missing),
      () => builder.useMetrics(new RecordingMetrics(), missing),
      () => builder.useValidation([missing]),
      () => builder.useCircuitBreaker(missing),
      () => builder.withUnhandledSink(missing),
      () => new NotificationPublisher([missing]),
      () => new HandlerRegistry().add('name', missing),
      () => new HandlerRegistry().add('', missing),
    ]) {
      assert.throws(action, TypeError);
    }

    for (const action of [
      () => builder.useTimeout(0),
      () => builder.useTimeout(2 ** 31),
      () => new CircuitBreaker(0, 1),
      () => new CircuitBreaker(1, 0),
    ]) {
      assert.throws(action, RangeError);
    }
    assert.equal(builder.build().count, 0);
  });
});
