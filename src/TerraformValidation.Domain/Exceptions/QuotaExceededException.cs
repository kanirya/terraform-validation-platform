namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when an action would exceed a plan quota. Carries the name of the limit that was reached
/// so the caller can inform the user which limit was hit and how to raise it (Requirements 25.2, 22.6).
/// </summary>
public class QuotaExceededException : PlatformException
{
    /// <summary>A human-readable name of the limit that was reached.</summary>
    public string LimitName { get; }

    /// <summary>The plan limit that was reached.</summary>
    public int Limit { get; }

    /// <summary>The count before the rejected action.</summary>
    public int CurrentCount { get; }

    public QuotaExceededException(string limitName, int limit, int currentCount, string message)
        : base("QUOTA_EXCEEDED", message)
    {
        LimitName = limitName;
        Limit = limit;
        CurrentCount = currentCount;
    }
}
