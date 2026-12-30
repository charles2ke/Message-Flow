import type { CancellationToken } from './CancellationToken.js';

/**
 * Receives the name of the handler that produced a response.
 *
 * @internal
 */
export type HandlerObserver = (handlerName: string) => void;

/**
 * An internal continuation that can carry observers through a nested composition.
 *
 * @internal
 */
export type ChainNextHandler<TRequest, TResponse> = (
  request: TRequest,
  cancellationToken: CancellationToken,
  observer?: HandlerObserver
) => Promise<TResponse>;

/**
 * Turns the step invoked when no handler accepted the request into an executable pipeline.
 *
 * @internal
 */
export type ChainComposer<TRequest, TResponse> = (
  terminal: ChainNextHandler<TRequest, TResponse>,
  observer?: HandlerObserver
) => ChainNextHandler<TRequest, TResponse>;

/**
 * Combines two optional observers.
 *
 * @internal
 */
export function combineObservers(
  first: HandlerObserver | undefined,
  second: HandlerObserver | undefined
): HandlerObserver | undefined {
  if (first === undefined || second === undefined) {
    return first ?? second;
  }

  return (handlerName) => {
    first(handlerName);
    second(handlerName);
  };
}
