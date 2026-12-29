import { ChainBuilder } from './ChainBuilder.js';

/**
 * Creates a builder for a chain that turns a request into a response.
 *
 * @typeParam TRequest - the type of the request flowing through the chain
 * @typeParam TResponse - the type of the response produced by the chain
 * @returns a new, empty builder
 */
export function createChain<TRequest, TResponse>(): ChainBuilder<
  TRequest,
  TResponse
> {
  return new ChainBuilder<TRequest, TResponse>();
}

// Re-export all public APIs
export { CancellationToken } from './CancellationToken.js';
export { CancellationTokenSource } from './CancellationTokenSource.js';
export type { Chain } from './Chain.js';
export { ChainBuilder, type Validator } from './ChainBuilder.js';
export {
  ChainTimeoutError,
  CircuitOpenError,
  DuplicateHandlerError,
  RequestValidationError,
  type ValidationError,
} from './ChainErrors.js';
export { ChainDiagnostics } from './ChainDiagnostics.js';
export { ChainLogLevel } from './ChainLogLevel.js';
export type { ChainLogger } from './ChainLogger.js';
export type { ChainMetrics, ChainOutcome } from './ChainMetrics.js';
export {
  describeChain,
  toMermaid,
  type ChainNode,
  type ChainNodeKind,
} from './ChainNode.js';
export type { ChainSpan } from './ChainSpan.js';
export type { ChainTracer } from './ChainTracer.js';
export { CircuitBreaker, type CircuitState } from './CircuitBreaker.js';
export { ComposedChain, type UnhandledSink } from './ComposedChain.js';
export type { Handler } from './Handler.js';
export { HandlerBase } from './HandlerBase.js';
export {
  defineHandler,
  HandlerRegistry,
  type HandlerDefinition,
  type HandlerRegistration,
  type HandlerResolver,
  type HandlerType,
  type RegisteredHandler,
} from './HandlerRegistry.js';
export type { NextHandler } from './NextHandler.js';
export {
  NotificationPublisher,
  type NotificationHandler,
  type PublishStrategy,
} from './NotificationPublisher.js';
export { RetryOptions } from './RetryOptions.js';
export { streamChain } from './streamChain.js';
export { UnhandledRequestError } from './UnhandledRequestError.js';
