// Provided by every supported runtime; declared here because the library compiles without the DOM or
// Node type definitions.
declare function setTimeout(callback: () => void, delayMs: number): unknown;
declare function clearTimeout(timer: unknown): void;
declare const performance: { now(): number };

/**
 * The longest delay a timer supports; a longer one would fire immediately.
 *
 * @internal
 */
export const MAX_DELAY = 2 ** 31 - 1;

/**
 * Gets the current time of a monotonic clock, in milliseconds.
 *
 * @internal
 */
export function now(): number {
  return performance.now();
}

/**
 * Runs a callback after a delay.
 *
 * @internal
 * @returns a function cancelling the callback
 */
export function schedule(callback: () => void, delayMs: number): () => void {
  const timer = setTimeout(callback, delayMs);
  return () => clearTimeout(timer);
}
