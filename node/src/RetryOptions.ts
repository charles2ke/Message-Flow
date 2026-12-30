import { isFailure } from './ChainErrors.js';
import { MAX_DELAY } from './timers.js';

/**
 * Configures the retry middleware. Delays are in milliseconds.
 */
export class RetryOptions {
  /** The maximum number of attempts, including the first one. Defaults to 3. */
  readonly maxAttempts: number = 3;

  /** The delay before the first retry. Defaults to 200. */
  readonly baseDelay: number = 200;

  /** The upper bound of the delay between two attempts. Defaults to 30 000. */
  readonly maxDelay: number = 30_000;

  /** The factor the delay is multiplied by after every attempt. Defaults to 2. */
  readonly backoffFactor: number = 2;

  /** The fraction of the delay that is randomised, between 0 (none) and 1 (all). Defaults to 0.5. */
  readonly jitter: number = 0.5;

  /**
   * Decides whether a failure is retried. By default every error is, except cancellations,
   * unhandled requests, invalid requests and requests rejected by a circuit breaker.
   */
  readonly shouldRetry: (error: unknown) => boolean = isFailure;

  /** The source of the jitter, returning a value between 0 and 1. */
  readonly random: () => number = Math.random;

  /**
   * Creates the options.
   *
   * @param options - the values replacing the defaults; fields set to `undefined` keep their
   * defaults
   * @throws {RangeError} an option is out of range
   */
  constructor(options: Partial<Omit<RetryOptions, 'getDelay'>> = {}) {
    Object.assign(
      this,
      Object.fromEntries(
        Object.entries(options).filter(([, value]) => value !== undefined)
      )
    );

    if (!Number.isInteger(this.maxAttempts) || this.maxAttempts < 1) {
      throw new RangeError('maxAttempts must be an integer of at least 1');
    }
    if (!(this.baseDelay >= 0)) {
      throw new RangeError('baseDelay must not be negative');
    }
    if (!(this.maxDelay >= 0 && this.maxDelay <= MAX_DELAY)) {
      throw new RangeError(`maxDelay must be between 0 and ${MAX_DELAY}`);
    }
    if (!(this.backoffFactor >= 1)) {
      throw new RangeError('backoffFactor must be at least 1');
    }
    if (!(this.jitter >= 0 && this.jitter <= 1)) {
      throw new RangeError('jitter must be between 0 and 1');
    }
  }

  /**
   * Computes the delay that follows a failed attempt.
   *
   * @param attempt - the number of the failed attempt, starting at 1
   * @returns the delay before the next attempt, in milliseconds
   * @throws {RangeError} `attempt` is less than 1
   */
  getDelay(attempt: number): number {
    if (!(attempt >= 1)) {
      throw new RangeError('attempt must be at least 1');
    }
    if (this.baseDelay === 0) {
      return 0;
    }

    const delay = this.baseDelay * this.backoffFactor ** (attempt - 1);
    return (
      Math.min(delay, this.maxDelay) * (1 - this.jitter * this.random())
    );
  }
}
