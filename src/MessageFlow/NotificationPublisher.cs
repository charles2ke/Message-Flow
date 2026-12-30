namespace MessageFlow;

/// <summary>
/// Publishes a notification to every registered handler. Contrary to a chain, every handler receives
/// the message and none of them produces a response.
/// </summary>
/// <typeparam name="TNotification">The type of the notification.</typeparam>
public sealed class NotificationPublisher<TNotification>
{
    private readonly INotificationHandler<TNotification>[] _handlers;
    private readonly PublishStrategy _strategy;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationPublisher{TNotification}"/> class.
    /// </summary>
    /// <param name="handlers">The handlers, in invocation order.</param>
    /// <param name="strategy">How the handlers are invoked.</param>
    /// <exception cref="ArgumentNullException"><paramref name="handlers"/> is or contains <see langword="null"/>.</exception>
    public NotificationPublisher(
        IEnumerable<INotificationHandler<TNotification>> handlers,
        PublishStrategy strategy = PublishStrategy.Sequential)
    {
        ArgumentNullException.ThrowIfNull(handlers);

        _handlers = [.. handlers];
        _strategy = strategy;

        foreach (var handler in _handlers)
        {
            ArgumentNullException.ThrowIfNull(handler, nameof(handlers));
        }
    }

    /// <summary>Gets the number of handlers.</summary>
    public int Count => _handlers.Length;

    /// <summary>
    /// Publishes the notification to every handler. Without any handler nothing happens.
    /// </summary>
    /// <param name="notification">The notification to publish.</param>
    /// <param name="cancellationToken">A token used to cancel the operation.</param>
    /// <returns>A task that completes when the handlers completed.</returns>
    /// <exception cref="AggregateException">
    /// Handlers failed and the strategy is not <see cref="PublishStrategy.Sequential"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The publication was cancelled, which takes precedence over the failures of the handlers.
    /// </exception>
    public async ValueTask PublishAsync(TNotification notification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_strategy == PublishStrategy.Parallel)
        {
            var publications = Array.ConvertAll(
                _handlers,
                handler => TryHandleAsync(handler, notification, cancellationToken));
            ThrowIfFailed(await Task.WhenAll(publications).ConfigureAwait(false), cancellationToken);
            return;
        }

        var failures = new Exception?[_handlers.Length];
        for (var i = 0; i < _handlers.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_strategy == PublishStrategy.Sequential)
            {
                try
                {
                    await _handlers[i].HandleAsync(notification, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw;
                }
            }
            else
            {
                failures[i] = await TryHandleAsync(_handlers[i], notification, cancellationToken).ConfigureAwait(false);
            }
        }

        ThrowIfFailed(failures, cancellationToken);
    }

    private static async Task<Exception?> TryHandleAsync(
        INotificationHandler<TNotification> handler,
        TNotification notification,
        CancellationToken cancellationToken)
    {
        try
        {
            await handler.HandleAsync(notification, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static void ThrowIfFailed(Exception?[] results, CancellationToken cancellationToken)
    {
        var failures = results.OfType<Exception>().ToArray();
        if (failures.Length > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new AggregateException(failures);
        }
    }
}
