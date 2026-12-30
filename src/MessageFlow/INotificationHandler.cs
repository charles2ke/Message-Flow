namespace MessageFlow;

/// <summary>
/// Reacts to a notification published to any number of handlers.
/// </summary>
/// <typeparam name="TNotification">The type of the notification.</typeparam>
public interface INotificationHandler<in TNotification>
{
    /// <summary>
    /// Handles the notification.
    /// </summary>
    /// <param name="notification">The published notification.</param>
    /// <param name="cancellationToken">A token used to cancel the operation.</param>
    /// <returns>A task that completes when the notification is handled.</returns>
    ValueTask HandleAsync(TNotification notification, CancellationToken cancellationToken);
}
