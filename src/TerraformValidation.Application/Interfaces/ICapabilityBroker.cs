namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Mediates every capability request made by a sandboxed plugin against that plugin's granted
/// permission set. A capability is granted <em>if and only if</em> it is explicitly present in the
/// installation's granted set; every other request is denied and the denied attempt is recorded in
/// the audit log (Requirements 16.5, 27.6 — least-privilege / Property 50).
/// </summary>
public interface ICapabilityBroker
{
    /// <summary>
    /// Evaluates whether the plugin installation may exercise <paramref name="capability"/>. Grants
    /// only when the capability is explicitly present in the installation's granted set; otherwise
    /// denies and audits the attempt.
    /// </summary>
    Task<CapabilityDecision> RequestCapabilityAsync(Guid installationId, string capability, CancellationToken ct = default);
}

/// <summary>
/// The outcome of a capability request: whether it was <see cref="Granted"/>, the capability that
/// was requested, and, for denials, the reason.
/// </summary>
public sealed record CapabilityDecision(Guid InstallationId, string Capability, bool Granted, string? DenialReason = null)
{
    public static CapabilityDecision Grant(Guid installationId, string capability)
        => new(installationId, capability, true);

    public static CapabilityDecision Deny(Guid installationId, string capability, string reason)
        => new(installationId, capability, false, reason);
}

/// <summary>
/// Pure decision logic for capability grants, isolated so it can be reasoned about and tested
/// independently of persistence and auditing. A capability is granted only when it appears — after
/// trimming — as an exact, case-sensitive member of the granted set; blank capabilities and empty
/// grant sets never match.
/// </summary>
public static class CapabilityEvaluation
{
    /// <summary>
    /// Returns <c>true</c> iff <paramref name="capability"/> is explicitly present in
    /// <paramref name="grantedCapabilities"/> (exact, case-sensitive, whitespace-trimmed match).
    /// </summary>
    public static bool IsGranted(IEnumerable<string>? grantedCapabilities, string? capability)
    {
        if (grantedCapabilities is null || string.IsNullOrWhiteSpace(capability))
            return false;

        var requested = capability.Trim();
        return grantedCapabilities.Any(
            granted => !string.IsNullOrWhiteSpace(granted)
                       && string.Equals(granted.Trim(), requested, StringComparison.Ordinal));
    }
}
