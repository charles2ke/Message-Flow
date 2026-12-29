namespace MessageFlow;

/// <summary>
/// A reason why a request is invalid.
/// </summary>
/// <param name="Field">The invalid field, or an empty string when the error concerns the whole request.</param>
/// <param name="Message">The message describing the error.</param>
public sealed record ValidationError(string Field, string Message);
