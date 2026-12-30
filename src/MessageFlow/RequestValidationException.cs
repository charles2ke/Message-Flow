namespace MessageFlow;

/// <summary>
/// Thrown by the validation middleware when a request is invalid.
/// </summary>
/// <param name="errors">The errors reported by every validator, in registration order.</param>
public sealed class RequestValidationException(IReadOnlyList<ValidationError> errors)
    : Exception($"The request failed validation with {errors.Count} error(s).")
{
    /// <summary>Gets the errors reported by every validator, in registration order.</summary>
    public IReadOnlyList<ValidationError> Errors { get; } = errors;
}
