namespace MessageFlow;

/// <summary>
/// Validates a request before the handlers of a chain see it.
/// </summary>
/// <typeparam name="TRequest">The type of the request to validate.</typeparam>
public interface IValidator<in TRequest>
{
    /// <summary>
    /// Validates the request.
    /// </summary>
    /// <param name="request">The request to validate.</param>
    /// <param name="cancellationToken">A token used to cancel the operation.</param>
    /// <returns>The errors of the request; empty when it is valid.</returns>
    ValueTask<IReadOnlyList<ValidationError>> ValidateAsync(TRequest request, CancellationToken cancellationToken);
}
