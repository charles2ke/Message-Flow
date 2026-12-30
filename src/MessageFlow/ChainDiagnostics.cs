using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MessageFlow;

/// <summary>
/// The diagnostic primitives the library exposes to tracing and metrics infrastructure such as OpenTelemetry.
/// </summary>
public static class ChainDiagnostics
{
    /// <summary>
    /// The name of the <see cref="System.Diagnostics.ActivitySource"/> the library emits activities on.
    /// Subscribe to it to collect chain traces, for example with
    /// <c>builder.AddSource(ChainDiagnostics.ActivitySourceName)</c>.
    /// </summary>
    public const string ActivitySourceName = "MessageFlow";

    /// <summary>The default name of the activity created by <c>UseTracing</c>.</summary>
    public const string ExecuteActivityName = "MessageFlow.Execute";

    /// <summary>The tag carrying the request type of the chain.</summary>
    public const string RequestTypeTag = "messageflow.request_type";

    /// <summary>The tag carrying the response type of the chain.</summary>
    public const string ResponseTypeTag = "messageflow.response_type";

    /// <summary>The version reported by <see cref="ActivitySource"/>.</summary>
    public const string ActivitySourceVersion = "1.0.0";

    /// <summary>
    /// Gets the <see cref="System.Diagnostics.ActivitySource"/> the library emits activities on.
    /// </summary>
    public static ActivitySource ActivitySource { get; } = new(ActivitySourceName, ActivitySourceVersion);

    /// <summary>
    /// The name of the <see cref="System.Diagnostics.Metrics.Meter"/> the library records metrics on.
    /// Subscribe to it with <c>builder.AddMeter(ChainDiagnostics.MeterName)</c>.
    /// </summary>
    public const string MeterName = "MessageFlow";

    /// <summary>The counter of the requests that entered a metered chain.</summary>
    public const string RequestCounterName = "messageflow.requests";

    /// <summary>The histogram of the request durations, in seconds.</summary>
    public const string RequestDurationName = "messageflow.request.duration";

    /// <summary>The counter of the responses, per handler that produced them.</summary>
    public const string HandledCounterName = "messageflow.handled";

    /// <summary>The tag carrying the name of the chain.</summary>
    public const string ChainNameTag = "messageflow.chain";

    /// <summary>The tag carrying the outcome of the request.</summary>
    public const string OutcomeTag = "messageflow.outcome";

    /// <summary>The tag carrying the name of the handler that produced the response.</summary>
    public const string HandlerNameTag = "messageflow.handler";

    /// <summary>Gets the <see cref="System.Diagnostics.Metrics.Meter"/> the library records metrics on.</summary>
    public static Meter Meter { get; } = new(MeterName, ActivitySourceVersion);

    internal static Counter<long> RequestCounter { get; } = Meter.CreateCounter<long>(RequestCounterName);

    internal static Histogram<double> RequestDuration { get; } = Meter.CreateHistogram<double>(RequestDurationName, "s");

    internal static Counter<long> HandledCounter { get; } = Meter.CreateCounter<long>(HandledCounterName);
}
