/**
 * The outcome of a request recorded by {@link ChainMetrics.recordRequest}.
 */
export type ChainOutcome = 'completed' | 'unhandled' | 'cancelled' | 'failed';

/**
 * Receives the measurements of the metrics middleware.
 *
 * The interface is intentionally minimal so the library stays dependency-free: an adapter over
 * an OpenTelemetry meter, or over any other metrics library, is a few lines of code.
 */
export interface ChainMetrics {
  /**
   * Records an executed request.
   *
   * @param chainName - the name identifying the chain
   * @param outcome - the outcome of the request
   * @param durationMs - the duration of the request, in milliseconds
   */
  recordRequest(
    chainName: string,
    outcome: ChainOutcome,
    durationMs: number
  ): void;

  /**
   * Records which handler produced a response.
   *
   * @param chainName - the name identifying the chain
   * @param handlerName - the name of the handler, or `fallback`
   */
  recordHandled(chainName: string, handlerName: string): void;
}
