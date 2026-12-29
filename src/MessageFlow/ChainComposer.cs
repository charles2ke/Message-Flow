namespace MessageFlow;

/// <summary>
/// Turns the step invoked when no handler accepted the request into the composed pipeline.
/// </summary>
/// <typeparam name="TRequest">The type of the request flowing through the chain.</typeparam>
/// <typeparam name="TResponse">The type of the response produced by the chain.</typeparam>
/// <param name="terminal">The step invoked when no handler accepted the request.</param>
/// <param name="observer">
/// Receives the name of the handler that produced each response, or <see langword="null"/> when the
/// pipeline is not observed and must not pay for it.
/// </param>
/// <returns>The composed pipeline.</returns>
internal delegate NextHandler<TRequest, TResponse> ChainComposer<TRequest, TResponse>(
    NextHandler<TRequest, TResponse> terminal,
    Action<string>? observer);
