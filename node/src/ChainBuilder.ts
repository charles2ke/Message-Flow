import { CancellationToken } from './CancellationToken.js';
import { CancellationTokenSource } from './CancellationTokenSource.js';
import type { Chain } from './Chain.js';
import {
  type ChainNextHandler,
  combineObservers,
  type ChainComposer,
  type HandlerObserver,
} from './ChainComposer.js';
import { ChainDiagnostics } from './ChainDiagnostics.js';
import {
  ChainTimeoutError,
  RequestValidationError,
  isCancellation,
  type ValidationError,
} from './ChainErrors.js';
import { ChainLogLevel } from './ChainLogLevel.js';
import type { ChainLogger } from './ChainLogger.js';
import type { ChainMetrics, ChainOutcome } from './ChainMetrics.js';
import {
  createNode,
  typeName,
  type ChainNode,
  type ChainNodeKind,
} from './ChainNode.js';
import type { ChainTracer } from './ChainTracer.js';
import type { CircuitBreaker } from './CircuitBreaker.js';
import { ComposedChain, type UnhandledSink } from './ComposedChain.js';
import type { Handler } from './Handler.js';
import type { NextHandler } from './NextHandler.js';
import { RetryOptions } from './RetryOptions.js';
import { MAX_DELAY, now, schedule } from './timers.js';
import { UnhandledRequestError } from './UnhandledRequestError.js';

/**
 * Returns the errors of a request, or an empty array when it is valid.
 *
 * @typeParam TRequest - the type of the request flowing through the chain
 */
export type Validator<TRequest> = (
  request: TRequest,
  cancellationToken: CancellationToken
) => Promise<readonly ValidationError[]>;

type HandlerFunction<TRequest, TResponse> = (
  request: TRequest,
  next: NextHandler<TRequest, TResponse>,
  cancellationToken: CancellationToken
) => Promise<TResponse>;

interface Step<TRequest, TResponse> {
  readonly node: ChainNode;
  readonly compose: ChainComposer<TRequest, TResponse>;
  /** Observes the steps registered after this one. */
  readonly observer?: HandlerObserver;
}

/**
 * Builds an immutable {@link Chain} from an ordered set of handlers.
 *
 * @typeParam TRequest - the type of the request flowing through the chain
 * @typeParam TResponse - the type of the response produced by the chain
 */
export class ChainBuilder<TRequest, TResponse> {
  private readonly steps: Step<TRequest, TResponse>[] = [];
  private fallback: NextHandler<TRequest, TResponse> | null = null;
  private unhandledSink: UnhandledSink<TRequest> | null = null;

  /**
   * Appends a handler to the end of the chain.
   *
   * @param handler - the handler to append (a Handler object or a plain function)
   * @param name - the name identifying the handler in {@link describeChain} and in the metrics;
   * defaults to the name of its class or function. Merged builders and chains are not renamed.
   * @returns the same builder instance, for chaining
   * @throws {TypeError} `handler` is `null` or `undefined`
   */
  use(
    handler:
      | Handler<TRequest, TResponse>
      | HandlerFunction<TRequest, TResponse>
      | ChainBuilder<TRequest, TResponse>
      | Chain<TRequest, TResponse>,
    name?: string
  ): this {
    if (handler === null || handler === undefined) {
      throw new TypeError('handler must not be null or undefined');
    }

    if (handler instanceof ChainBuilder) {
      this.steps.push({
        node: handler.describe(),
        compose: handler.createComposer(),
      });
      return this;
    }

    if (this.isChain(handler)) {
      if (handler instanceof ComposedChain) {
        this.steps.push({
          node: handler.description,
          compose: handler.composer(),
        });
        return this;
      }

      return this.add(
        name ?? typeName(handler),
        'external',
        (request, _next, cancellationToken) =>
          handler.execute(request, cancellationToken)
      );
    }

    return this.isHandlerObject(handler)
      ? this.add(
          name ?? typeName(handler),
          'handler',
          (request, next, cancellationToken) =>
            handler.handle(request, next, cancellationToken)
        )
      : this.add(name ?? (handler.name || 'inline'), 'handler', handler);
  }

  /**
   * Appends a handler that only runs when `predicate` matches the request; otherwise the
   * request flows to the next handler.
   *
   * @param predicate - decides whether the handler is responsible for the request
   * @param handler - produces the response for accepted requests
   * @param name - the name identifying the handler in {@link describeChain} and in the metrics
   * @returns the same builder instance, for chaining
   * @throws {TypeError} `predicate` or `handler` is `null` or `undefined`
   */
  useWhen(
    predicate: (request: TRequest) => boolean,
    handler: NextHandler<TRequest, TResponse>,
    name = 'when'
  ): this {
    if (predicate === null || predicate === undefined) {
      throw new TypeError('predicate must not be null or undefined');
    }
    if (handler === null || handler === undefined) {
      throw new TypeError('handler must not be null or undefined');
    }

    return this.add(name, 'handler', (request, next, cancellationToken) =>
      predicate(request)
        ? handler(request, cancellationToken)
        : next(request, cancellationToken)
    );
  }

  /**
   * Appends a nested sub-chain that only runs when `predicate` matches the request.
   *
   * When the predicate does not match, the request skips the branch entirely and flows to the
   * next handler of the parent chain. When it does match but no handler of the branch accepts the
   * request, the request falls through to the next handler of the parent chain as well — unless the
   * branch configures its own fallback, which then becomes the terminal step of the branch. The
   * branch is configured immediately and composed at {@link build} time, so it costs a single
   * extra call per request. It counts as one handler towards {@link Chain.count}, regardless of
   * how many handlers it contains.
   *
   * @param predicate - decides whether the request enters the branch
   * @param configure - adds the handlers of the branch to the supplied builder
   * @param name - the name identifying the branch in {@link describeChain}
   * @returns the same builder instance, for chaining
   * @throws {TypeError} `predicate` or `configure` is `null` or `undefined`
   */
  useBranch(
    predicate: (request: TRequest) => boolean,
    configure: (builder: ChainBuilder<TRequest, TResponse>) => void,
    name = 'branch'
  ): this {
    if (predicate === null || predicate === undefined) {
      throw new TypeError('predicate must not be null or undefined');
    }
    if (configure === null || configure === undefined) {
      throw new TypeError('configure must not be null or undefined');
    }

    const branch = new ChainBuilder<TRequest, TResponse>();
    configure(branch);
    const branchComposer = branch.createComposer();

    this.steps.push({
      node: branch.describe(name, 'branch'),
      compose: (nextHandler, observer) => {
        const branchPipeline = branchComposer(nextHandler, observer);
        return (request, cancellationToken, additionalObserver) =>
          predicate(request)
            ? branchPipeline(request, cancellationToken, additionalObserver)
            : nextHandler(request, cancellationToken, additionalObserver);
      },
    });

    return this;
  }

  /**
   * Appends a middleware that logs the start, the completion and the failure of every request
   * flowing through the remainder of the chain.
   *
   * Only the chain name and durations are logged; the request itself is never written to the log,
   * so no payload can leak into log storage. Failures are logged at {@link ChainLogLevel.Error} and
   * the exception is propagated unchanged.
   *
   * @param logger - the logger receiving the entries
   * @param level - the level used for the start and completion entries (defaults to {@link ChainLogLevel.Debug})
   * @param chainName - the name identifying the chain in the log entries (defaults to "MessageFlow")
   * @returns the same builder instance, for chaining
   * @throws {TypeError} any argument is `null` or `undefined`
   */
  useLogging(
    logger: ChainLogger,
    level: ChainLogLevel = ChainLogLevel.Debug,
    chainName: string = ChainDiagnostics.TRACER_NAME
  ): this {
    if (logger === null || logger === undefined) {
      throw new TypeError('logger must not be null or undefined');
    }
    if (level === null || level === undefined) {
      throw new TypeError('level must not be null or undefined');
    }
    if (chainName === null || chainName === undefined) {
      throw new TypeError('chainName must not be null or undefined');
    }

    return this.add('logging', 'middleware', async (request, next, cancellationToken) => {
      if (logger.isEnabled(level)) {
        logger.log(level, `Executing chain ${chainName}.`, null);
      }

      const timestamp = Date.now();

      try {
        const response = await next(request, cancellationToken);

        if (logger.isEnabled(level)) {
          logger.log(
            level,
            `Executed chain ${chainName} in ${elapsed(timestamp)} ms.`,
            null
          );
        }

        return response;
      } catch (error: unknown) {
        if (logger.isEnabled(ChainLogLevel.Error)) {
          logger.log(
            ChainLogLevel.Error,
            `Chain ${chainName} failed after ${elapsed(timestamp)} ms.`,
            error
          );
        }
        throw error;
      }
    });
  }

  /**
   * Appends a middleware that wraps the remainder of the chain in a {@link ChainSpan}.
   *
   * Failures mark the span as failed and propagate the exception unchanged. The span is always
   * ended, whether the request succeeded or not.
   *
   * @param tracer - the tracer creating the spans
   * @param spanName - the name of the created span (defaults to {@link ChainDiagnostics.EXECUTE_SPAN_NAME})
   * @param requestType - the request type reported on the span, may be `null`
   * @param responseType - the response type reported on the span, may be `null`
   * @returns the same builder instance, for chaining
   * @throws {TypeError} `tracer` or `spanName` is `null` or `undefined`
   * @throws {TypeError} `spanName` is empty
   */
  useTracing(
    tracer: ChainTracer,
    spanName: string = ChainDiagnostics.EXECUTE_SPAN_NAME,
    requestType: string | null = null,
    responseType: string | null = null
  ): this {
    if (tracer === null || tracer === undefined) {
      throw new TypeError('tracer must not be null or undefined');
    }
    if (spanName === null || spanName === undefined) {
      throw new TypeError('spanName must not be null or undefined');
    }
    if (spanName === '') {
      throw new TypeError('spanName must not be empty');
    }

    return this.add('tracing', 'middleware', async (request, next, cancellationToken) => {
      const span = tracer.startSpan(spanName, requestType, responseType);

      if (span === null || span === undefined) {
        throw new TypeError('ChainTracer.startSpan must not return null');
      }

      try {
        const response = await next(request, cancellationToken);
        span.setOk();
        return response;
      } catch (error: unknown) {
        span.setError(error);
        throw error;
      } finally {
        span.close();
      }
    });
  }

  /**
   * Appends a middleware that records the metrics of the remainder of the chain.
   *
   * Every request is recorded with its outcome and duration, and every response with the name of the
   * handler that produced it. When used in a branch or merged fragment, it also observes responses
   * from the parent continuation reached by fall-through. The request itself is never recorded.
   *
   * @param metrics - receives the measurements
   * @param chainName - the name identifying the chain
   * @returns the same builder instance, for chaining
   * @throws {TypeError} any argument is `null` or `undefined`
   */
  useMetrics(
    metrics: ChainMetrics,
    chainName: string = ChainDiagnostics.TRACER_NAME
  ): this {
    if (metrics === null || metrics === undefined) {
      throw new TypeError('metrics must not be null or undefined');
    }
    if (chainName === null) {
      throw new TypeError('chainName must not be null or undefined');
    }

    return this.add(
      'metrics',
      'middleware',
      async (request, next, cancellationToken) => {
        const startedAt = now();
        let outcome: ChainOutcome = 'completed';

        try {
          return await next(request, cancellationToken);
        } catch (error: unknown) {
          if (error instanceof UnhandledRequestError) {
            outcome = 'unhandled';
          } else {
            outcome = isCancellation(error) ? 'cancelled' : 'failed';
          }
          throw error;
        } finally {
          metrics.recordRequest(chainName, outcome, now() - startedAt);
        }
      },
      (handlerName) => metrics.recordHandled(chainName, handlerName)
    );
  }

  /**
   * Appends a middleware that stops invalid requests before the remainder of the chain.
   *
   * Every validator runs, in order, and their errors are aggregated.
   *
   * @param validators - return the errors of the request, empty when it is valid
   * @param onInvalid - creates the response of an invalid request from its errors; without it, the
   * chain rejects with {@link RequestValidationError}
   * @returns the same builder instance, for chaining
   * @throws {TypeError} a validator is not a function
   */
  useValidation(
    validators: Iterable<Validator<TRequest>>,
    onInvalid?: (
      request: TRequest,
      errors: readonly ValidationError[]
    ) => TResponse
  ): this {
    const snapshot = [...validators];
    if (!snapshot.every((validator) => typeof validator === 'function')) {
      throw new TypeError('validators must be functions');
    }

    return this.add(
      'validation',
      'middleware',
      async (request, next, cancellationToken) => {
        const errors: ValidationError[] = [];
        for (const validator of snapshot) {
          errors.push(...(await validator(request, cancellationToken)));
        }

        if (errors.length === 0) {
          return next(request, cancellationToken);
        }
        if (onInvalid === undefined) {
          throw new RequestValidationError(errors);
        }
        return onInvalid(request, errors);
      }
    );
  }

  /**
   * Appends a middleware that rejects with {@link ChainTimeoutError} when the remainder of the chain
   * takes too long.
   *
   * When the timeout elapses the token received by the remainder of the chain is cancelled. A
   * handler that ignores its token is abandoned: it keeps running and its outcome is discarded. A
   * handler that blocks the event loop cannot be timed out. Register the retry before the timeout to
   * limit each attempt, or after it to limit all the attempts together.
   *
   * @param timeoutMs - the time the remainder of the chain has to complete, in milliseconds
   * @returns the same builder instance, for chaining
   * @throws {RangeError} `timeoutMs` is not positive or exceeds what a timer supports (24.8 days)
   */
  useTimeout(timeoutMs: number): this {
    if (!(timeoutMs > 0 && timeoutMs <= MAX_DELAY)) {
      throw new RangeError(`timeoutMs must be between 0 and ${MAX_DELAY}`);
    }

    return this.add(
      'timeout',
      'middleware',
      async (request, next, cancellationToken) => {
        const source = new CancellationTokenSource(cancellationToken);
        let cancelTimer = (): void => {};
        const elapsed = new Promise<never>((_resolve, reject) => {
          cancelTimer = schedule(() => {
            source.cancel();
            reject(new ChainTimeoutError(timeoutMs));
          }, timeoutMs);
        });

        try {
          return await Promise.race([next(request, source.token()), elapsed]);
        } finally {
          cancelTimer();
        }
      }
    );
  }

  /**
   * Appends a middleware that executes the remainder of the chain again when it fails.
   *
   * The last failure is thrown unchanged. Nothing is retried once the token is cancelled; a token
   * cancelled during a delay is noticed when the delay ends. The handlers after the middleware can
   * run several times for one request, so they must be idempotent.
   *
   * @param options - the options; defaults to three attempts
   * @returns the same builder instance, for chaining
   */
  useRetry(options: RetryOptions = new RetryOptions()): this {
    return this.add(
      'retry',
      'middleware',
      async (request, next, cancellationToken) => {
        for (let attempt = 1; ; attempt++) {
          try {
            return await next(request, cancellationToken);
          } catch (error: unknown) {
            if (
              attempt >= options.maxAttempts ||
              cancellationToken.isCancellationRequested() ||
              !options.shouldRetry(error)
            ) {
              throw error;
            }
          }

          await new Promise<void>((resolve) => {
            schedule(resolve, options.getDelay(attempt));
          });
          cancellationToken.throwIfCancellationRequested();
        }
      }
    );
  }

  /**
   * Appends a middleware that rejects with {@link CircuitOpenError} while the circuit is open.
   *
   * @param circuitBreaker - the breaker, shared by every chain calling the same dependency
   * @returns the same builder instance, for chaining
   * @throws {TypeError} `circuitBreaker` is `null` or `undefined`
   */
  useCircuitBreaker(circuitBreaker: CircuitBreaker): this {
    if (circuitBreaker === null || circuitBreaker === undefined) {
      throw new TypeError('circuitBreaker must not be null or undefined');
    }

    return this.add(
      'circuitBreaker',
      'middleware',
      async (request, next, cancellationToken) => {
        const permit = circuitBreaker.enter();
        let response: TResponse;
        try {
          response = await next(request, cancellationToken);
        } catch (error: unknown) {
          circuitBreaker.fail(permit, error);
          throw error;
        }
        circuitBreaker.succeed(permit);
        return response;
      }
    );
  }

  /**
   * Sets the sink observing every request no handler accepted, for example a dead-letter queue.
   *
   * The sink runs before the fallback, or before {@link UnhandledRequestError} is thrown when there
   * is none, and does not change the outcome. A failure of the sink propagates, so a request is
   * never dropped silently. When the chain is merged into another one without a fallback of its own,
   * its unhandled requests flow to the parent chain and are therefore reported to the sink of the
   * parent instead.
   *
   * @param sink - observes the request
   * @returns the same builder instance, for chaining
   * @throws {TypeError} `sink` is `null` or `undefined`
   */
  withUnhandledSink(sink: UnhandledSink<TRequest>): this {
    if (sink === null || sink === undefined) {
      throw new TypeError('sink must not be null or undefined');
    }

    this.unhandledSink = sink;
    return this;
  }

  /**
   * Sets the terminal step invoked when no handler accepted the request. Without a fallback the
   * chain rejects with {@link UnhandledRequestError} instead.
   *
   * @param fallback - the terminal handler
   * @returns the same builder instance, for chaining
   * @throws {TypeError} `fallback` is `null` or `undefined`
   */
  withFallback(fallback: NextHandler<TRequest, TResponse>): this {
    if (fallback === null || fallback === undefined) {
      throw new TypeError('fallback must not be null or undefined');
    }

    this.fallback = fallback;
    return this;
  }

  /**
   * Composes the configured handlers into an immutable chain.
   *
   * @returns the composed chain
   */
  build(): Chain<TRequest, TResponse> {
    return new ComposedChain(
      this.createComposer(),
      this.steps.length,
      this.describe(),
      this.unhandledSink
    );
  }

  /** Appends a step; `handlerObserver` observes the steps registered after it. */
  private add(
    name: string,
    kind: ChainNodeKind,
    handler: HandlerFunction<TRequest, TResponse>,
    handlerObserver?: HandlerObserver
  ): this {
    this.steps.push({
      node: createNode(name, kind),
      compose: (next, observer) => {
        const observed = observe(name, handler, next, observer);
        return observer === undefined
          ? (request, cancellationToken, additionalObserver) =>
              additionalObserver === undefined
                ? handler(request, next, cancellationToken)
                : observed(request, cancellationToken, additionalObserver)
          : observed;
      },
      observer: handlerObserver,
    });
    return this;
  }

  private describe(name = 'chain', kind: ChainNodeKind = 'chain'): ChainNode {
    return createNode(
      name,
      kind,
      this.fallback !== null,
      this.steps.map((step) => step.node)
    );
  }

  /**
   * Snapshots the configured handlers into an open composition: a function turning the step invoked
   * when no handler accepted the request into the composed pipeline.
   *
   * @internal
   * @returns the open composition of the configured handlers
   */
  private createComposer(): ChainComposer<TRequest, TResponse> {
    const snapshot = [...this.steps];
    const snapshotFallback = this.fallback;
    const snapshotSink = this.unhandledSink;

    return (terminal, observer) => {
      // An observer only sees the steps registered after it, so the observers accumulate from the
      // first step to the last one before composing in the opposite direction.
      const observers: (HandlerObserver | undefined)[] = [];
      let last = observer;
      let localLast: HandlerObserver | undefined;
      for (const step of snapshot) {
        observers.push(last);
        last = combineObservers(last, step.observer);
        localLast = combineObservers(localLast, step.observer);
      }

      const localObserver = localLast;
      let pipeline: ChainNextHandler<TRequest, TResponse> =
        snapshotFallback === null
          ? localObserver === undefined
            ? terminal
            : (request, cancellationToken, additionalObserver) =>
                terminal(
                  request,
                  cancellationToken,
                  combineObservers(localObserver, additionalObserver)
                )
          : composeFallback(snapshotFallback, snapshotSink, last);

      for (let i = snapshot.length - 1; i >= 0; i--) {
        pipeline = snapshot[i].compose(pipeline, observers[i]);
      }

      return pipeline;
    };
  }

  private isHandlerObject(
    value: unknown
  ): value is Handler<TRequest, TResponse> {
    return (
      typeof value === 'object' &&
      value !== null &&
      'handle' in value &&
      typeof value.handle === 'function'
    );
  }

  private isChain(value: unknown): value is Chain<TRequest, TResponse> {
    return (
      typeof value === 'object' &&
      value !== null &&
      'execute' in value &&
      typeof value.execute === 'function' &&
      'count' in value
    );
  }
}

/** Reports the requests reaching the fallback to the sink and to the observer. */
function composeFallback<TRequest, TResponse>(
  fallback: NextHandler<TRequest, TResponse>,
  sink: UnhandledSink<TRequest> | null,
  observer: HandlerObserver | undefined
): ChainNextHandler<TRequest, TResponse> {
  return async (request, cancellationToken, additionalObserver) => {
    await sink?.(request, cancellationToken);
    const response = await fallback(request, cancellationToken);
    combineObservers(observer, additionalObserver)?.('fallback');
    return response;
  };
}

/** Reports the handler as the one that produced the response unless it delegated. */
function observe<TRequest, TResponse>(
  name: string,
  handler: HandlerFunction<TRequest, TResponse>,
  next: ChainNextHandler<TRequest, TResponse>,
  observer: HandlerObserver | undefined
): ChainNextHandler<TRequest, TResponse> {
  return async (request, cancellationToken, additionalObserver) => {
    let delegated = false;
    const response = await handler(
      request,
      (nextRequest, nextToken) => {
        delegated = true;
        return next(nextRequest, nextToken, additionalObserver);
      },
      cancellationToken
    );

    if (!delegated) {
      combineObservers(observer, additionalObserver)?.(name);
    }
    return response;
  };
}

function elapsed(timestamp: number): string {
  const elapsedMilliseconds = Date.now() - timestamp;
  return elapsedMilliseconds.toFixed(3);
}
