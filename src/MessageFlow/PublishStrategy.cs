namespace MessageFlow;

/// <summary>
/// How a <see cref="NotificationPublisher{TNotification}"/> invokes its handlers.
/// </summary>
public enum PublishStrategy
{
    /// <summary>One after the other; the first failure stops the publication and is rethrown.</summary>
    Sequential,

    /// <summary>One after the other; every handler runs and the failures are aggregated.</summary>
    SequentialContinueOnError,

    /// <summary>All at once; every handler runs and the failures are aggregated.</summary>
    Parallel,
}
