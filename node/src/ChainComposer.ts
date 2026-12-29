import type { NextHandler } from './NextHandler.js';

/**
 * Receives the name of the handler that produced a response.
 *
 * @internal
 */
export type HandlerObserver = (handlerName: string) => void;

/**
 * Turns the step invoked when no handler accepted the request into an executable pipeline.
 *
 * @internal
 */
export type ChainComposer<TRequest, TResponse> = (
  terminal: NextHandler<TRequest, TResponse>,
  observer?: HandlerObserver
) => NextHandler<TRequest, TResponse>;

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
