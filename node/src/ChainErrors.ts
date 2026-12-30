import { UnhandledRequestError } from './UnhandledRequestError.js';

/**
 * A reason why a request is invalid. It is a value, not an error to throw.
 */
export interface ValidationError {
  /** The invalid field, or an empty string when the error concerns the whole request. */
  readonly field: string;
  /** The message describing the error. */
  readonly message: string;
}

/**
 * Thrown by the validation middleware when a request is invalid.
 */
export class RequestValidationError extends Error {
  /**
   * The errors reported by every validator, in registration order.
   */
  readonly errors: readonly ValidationError[];

  /**
   * Creates an error carrying the validation errors.
   *
   * @param errors - the errors reported by the validators
   */
  constructor(errors: readonly ValidationError[]) {
    super(`The request failed validation with ${errors.length} error(s).`);
    this.name = 'RequestValidationError';
    this.errors = errors;
  }
}

/**
 * Thrown by the timeout middleware when the remainder of the chain takes too long.
 */
export class ChainTimeoutError extends Error {
  /**
   * Creates an error for the given timeout.
   *
   * @param timeoutMs - the timeout that elapsed, in milliseconds
   */
  constructor(readonly timeoutMs: number) {
    super('The chain did not complete within the configured timeout.');
    this.name = 'ChainTimeoutError';
  }
}

/**
 * Thrown by the circuit breaker middleware when it rejects a request.
 */
export class CircuitOpenError extends Error {
  /**
   * Creates the error.
   */
  constructor() {
    super('The circuit is open; the request was not executed.');
    this.name = 'CircuitOpenError';
  }
}

/**
 * Thrown when two handlers are registered under the same name.
 */
export class DuplicateHandlerError extends Error {
  /**
   * Creates an error for the given name.
   *
   * @param handlerName - the name that is already registered
   */
  constructor(readonly handlerName: string) {
    super(`A handler named '${handlerName}' is already registered.`);
    this.name = 'DuplicateHandlerError';
  }
}

/**
 * Tells whether an error reports a cancellation, either by a `CancellationToken` or by an
 * `AbortSignal`.
 *
 * @internal
 */
export function isCancellation(error: unknown): boolean {
  return (
    error instanceof Error &&
    (error.name === 'CancellationError' || error.name === 'AbortError')
  );
}

/**
 * Tells the failure of a dependency apart from the outcomes a resilience policy must not react to:
 * cancellations, unhandled requests, invalid requests and requests rejected by a circuit breaker.
 *
 * @internal
 */
export function isFailure(error: unknown): boolean {
  return !(
    isCancellation(error) ||
    error instanceof UnhandledRequestError ||
    error instanceof RequestValidationError ||
    error instanceof CircuitOpenError
  );
}
