import { CircuitOpenError, isFailure } from './ChainErrors.js';
import { now } from './timers.js';

/**
 * The state of a {@link CircuitBreaker}:
 *
 * - `closed`: requests are executed and consecutive failures are counted
 * - `open`: requests are rejected until the break duration elapses
 * - `halfOpen`: a single request is executed to find out whether the circuit can close
 */
export type CircuitState = 'closed' | 'open' | 'halfOpen';

/**
 * Stops sending requests to a failing dependency until it had time to recover.
 *
 * The breaker opens after a number of consecutive failures and rejects requests with
 * {@link CircuitOpenError}. Once the break duration elapsed it lets a single request through: the
 * circuit closes when it succeeds and opens again when it fails. Cancellations, unhandled requests
 * and invalid requests are not failures. The breaker holds the state of one dependency, so share
 * the same instance between every chain calling that dependency.
 */
export class CircuitBreaker {
  private currentState: CircuitState = 'closed';
  private failures = 0;
  private openedAt = 0;
  private probing = false;
  // Incremented on every transition, so that a request which started before a transition cannot
  // change the state the breaker moved to in the meantime.
  private generation = 0;

  /**
   * Creates a closed circuit breaker.
   *
   * @param failureThreshold - the number of consecutive failures that opens the circuit
   * @param breakDurationMs - how long the circuit stays open, in milliseconds
   * @param clock - returns the current time, in milliseconds
   * @throws {RangeError} `failureThreshold` is less than 1 or `breakDurationMs` is not positive
   */
  constructor(
    private readonly failureThreshold: number,
    private readonly breakDurationMs: number,
    private readonly clock: () => number = now
  ) {
    if (!(failureThreshold >= 1)) {
      throw new RangeError('failureThreshold must be at least 1');
    }
    if (!(breakDurationMs > 0)) {
      throw new RangeError('breakDurationMs must be positive');
    }
  }

  /**
   * Gets the current state of the circuit.
   */
  get state(): CircuitState {
    if (
      this.currentState === 'open' &&
      this.clock() - this.openedAt >= this.breakDurationMs
    ) {
      this.transitionTo('halfOpen');
    }
    return this.currentState;
  }

  /**
   * Asks to execute a request.
   *
   * @internal
   * @returns the permit to report the outcome of the request with
   */
  enter(): number {
    const state = this.state;
    if (state === 'open' || this.probing) {
      throw new CircuitOpenError();
    }

    this.probing = state === 'halfOpen';
    return this.generation;
  }

  /**
   * Reports that a request succeeded.
   *
   * @internal
   */
  succeed(permit: number): void {
    if (permit !== this.generation) {
      return;
    }

    this.failures = 0;
    if (this.probing) {
      this.transitionTo('closed');
    }
  }

  /**
   * Reports that a request failed.
   *
   * @internal
   */
  fail(permit: number, error: unknown): void {
    if (permit !== this.generation) {
      return;
    }

    if (!isFailure(error)) {
      this.probing = false;
      return;
    }

    this.failures++;
    if (this.probing || this.failures >= this.failureThreshold) {
      this.openedAt = this.clock();
      this.transitionTo('open');
    }
  }

  private transitionTo(state: CircuitState): void {
    this.currentState = state;
    this.failures = 0;
    this.probing = false;
    this.generation++;
  }
}
