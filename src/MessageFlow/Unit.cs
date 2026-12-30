namespace MessageFlow;

/// <summary>
/// The response of a chain whose requests produce no response.
/// </summary>
public readonly record struct Unit
{
    /// <summary>Gets the only value of the type.</summary>
    public static Unit Value => default;
}
