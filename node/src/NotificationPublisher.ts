import { CancellationToken } from './CancellationToken.js';

/**
 * Reacts to a notification.
 *
 * @typeParam TNotification - the type of the notification
 */
export type NotificationHandler<TNotification> = (
  notification: TNotification,
  cancellationToken: CancellationToken
) => Promise<void>;

/**
 * How a {@link NotificationPublisher} invokes its handlers:
 *
 * - `sequential`: one after the other; the first failure stops the publication and is thrown
 * - `sequentialContinueOnError`: one after the other; every handler runs and the failures are
 *   aggregated
 * - `parallel`: all at once; every handler runs and the failures are aggregated
 */
export type PublishStrategy =
  | 'sequential'
  | 'sequentialContinueOnError'
  | 'parallel';

/**
 * Publishes a notification to every registered handler. Contrary to a chain, every handler receives
 * the message and none of them produces a response.
 *
 * @typeParam TNotification - the type of the notification
 */
export class NotificationPublisher<TNotification> {
  private readonly handlers: readonly NotificationHandler<TNotification>[];

  /**
   * Creates a publisher.
   *
   * @param handlers - the handlers, in invocation order
   * @param strategy - how the handlers are invoked
   * @throws {TypeError} a handler is not a function
   */
  constructor(
    handlers: Iterable<NotificationHandler<TNotification>>,
    private readonly strategy: PublishStrategy = 'sequential'
  ) {
    this.handlers = [...handlers];
    if (!this.handlers.every((handler) => typeof handler === 'function')) {
      throw new TypeError('handlers must be functions');
    }
  }

  /**
   * Gets the number of handlers.
   */
  get count(): number {
    return this.handlers.length;
  }

  /**
   * Publishes the notification to every handler. Without any handler nothing happens.
   *
   * A cancellation takes precedence over the failures of the handlers.
   *
   * @param notification - the notification to publish
   * @param cancellationToken - a token used to cancel the operation
   * @throws {AggregateError} handlers failed and the strategy is not `sequential`
   */
  async publish(
    notification: TNotification,
    cancellationToken: CancellationToken = CancellationToken.none()
  ): Promise<void> {
    cancellationToken.throwIfCancellationRequested();

    const failures: unknown[] = [];
    if (this.strategy === 'parallel') {
      const results = await Promise.allSettled(
        this.handlers.map(async (handler) =>
          handler(notification, cancellationToken)
        )
      );
      for (const result of results) {
        if (result.status === 'rejected') {
          failures.push(result.reason);
        }
      }
    } else {
      for (const handler of this.handlers) {
        cancellationToken.throwIfCancellationRequested();
        try {
          await handler(notification, cancellationToken);
        } catch (error: unknown) {
          if (this.strategy === 'sequential') {
            cancellationToken.throwIfCancellationRequested();
            throw error;
          }
          failures.push(error);
        }
      }
    }

    if (failures.length > 0) {
      cancellationToken.throwIfCancellationRequested();
      throw new AggregateError(
        failures,
        `${failures.length} notification handler(s) failed.`
      );
    }
  }
}
