import { CancellationToken } from './CancellationToken.js';
import type { Chain } from './Chain.js';

/**
 * Sends a request through a chain that responds with a stream, and yields its items.
 *
 * The chain runs when the iteration starts. Middlewares wrap the production of the stream, not its
 * iteration: a retry, a timeout or a metric does not cover the items.
 *
 * @typeParam TRequest - the type of the request flowing through the chain
 * @typeParam TItem - the type of the items of the response
 * @param chain - a chain whose handlers return an async iterable
 * @param request - the request to process
 * @param cancellationToken - a token checked before every item
 * @returns the items of the response
 */
export async function* streamChain<TRequest, TItem>(
  chain: Chain<TRequest, AsyncIterable<TItem>>,
  request: TRequest,
  cancellationToken: CancellationToken = CancellationToken.none()
): AsyncGenerator<TItem, void, undefined> {
  for await (const item of await chain.execute(request, cancellationToken)) {
    cancellationToken.throwIfCancellationRequested();
    yield item;
  }
}
