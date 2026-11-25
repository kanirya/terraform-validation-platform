using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Services;

/// <summary>
/// Pure state machine that governs a Design's review lifecycle (Requirements 13.6–13.8).
///
/// <para>
/// The derived status is a total function of the accumulated review facts — the requested
/// reviewers, the reviewers who have approved, and whether a reviewer has requested changes — and
/// obeys the rule captured by Property 34: a submitted Design is <see cref="ReviewStatus.Approved"/>
/// if and only if every requested reviewer has approved and no change request is outstanding; it is
/// <see cref="ReviewStatus.ChangesRequested"/> whenever a reviewer has requested changes; otherwise
/// it is <see cref="ReviewStatus.InReview"/>. A Design that has not been submitted stays
/// <see cref="ReviewStatus.None"/>.
/// </para>
/// </summary>
public static class ReviewStateMachine
{
    /// <summary>
    /// Records a submit-for-review transition (AC 13.6): the state moves to
    /// <see cref="ReviewStatus.InReview"/>, the requested reviewers are recorded (de-duplicated),
    /// and any prior approvals / change request from an earlier review round are cleared.
    /// </summary>
    public static void Submit(ReviewState state, IEnumerable<Guid> requestedReviewers, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(requestedReviewers);

        state.RequestedReviewers = requestedReviewers.Distinct().ToList();
        state.Approvals = new List<Guid>();
        state.ChangesRequestedBy = null;
        state.Status = ReviewStatus.InReview;
        state.UpdatedAt = now;
    }

    /// <summary>
    /// Records an approval from <paramref name="reviewerId"/> (AC 13.7) and recomputes the derived
    /// status. When all requested reviewers have approved, the status becomes
    /// <see cref="ReviewStatus.Approved"/>. An approval from the reviewer who previously requested
    /// changes clears that outstanding change request.
    /// </summary>
    public static void Approve(ReviewState state, Guid reviewerId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (!state.Approvals.Contains(reviewerId))
            state.Approvals.Add(reviewerId);

        if (state.ChangesRequestedBy == reviewerId)
            state.ChangesRequestedBy = null;

        state.Status = Evaluate(state);
        state.UpdatedAt = now;
    }

    /// <summary>
    /// Records a change request from <paramref name="reviewerId"/> (AC 13.8): the state moves to
    /// <see cref="ReviewStatus.ChangesRequested"/> and the requesting reviewer is recorded. That
    /// reviewer's prior approval, if any, is withdrawn so the accumulated facts stay consistent.
    /// </summary>
    public static void RequestChanges(ReviewState state, Guid reviewerId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(state);

        state.ChangesRequestedBy = reviewerId;
        state.Approvals.Remove(reviewerId);

        state.Status = Evaluate(state);
        state.UpdatedAt = now;
    }

    /// <summary>
    /// Derives the review status from the current accumulated facts. A Design that has not been
    /// submitted (still <see cref="ReviewStatus.None"/>) stays there; otherwise change requests take
    /// precedence, then full approval, then in-review. (Property 34)
    /// </summary>
    public static ReviewStatus Evaluate(ReviewState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        // Not yet submitted for review.
        if (state.Status == ReviewStatus.None)
            return ReviewStatus.None;

        if (state.ChangesRequestedBy is not null)
            return ReviewStatus.ChangesRequested;

        if (state.RequestedReviewers.Count > 0 &&
            state.RequestedReviewers.All(r => state.Approvals.Contains(r)))
            return ReviewStatus.Approved;

        return ReviewStatus.InReview;
    }
}
