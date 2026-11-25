using System.Diagnostics;

namespace TerraformValidation.Tests.Unit.Observability;

/// <summary>
/// Test helper that registers an <see cref="ActivityListener"/> for a single
/// <see cref="ActivitySource"/> name and records every activity started while it is alive.
///
/// <para>
/// Needed because <see cref="ActivitySource.StartActivity(string, ActivityKind)"/> returns
/// <c>null</c> when nothing is listening — production code treats that as "untraced and carry on",
/// so a test that wants to assert span parentage must supply the listener itself.
/// </para>
/// </summary>
internal sealed class ActivityCapture : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly List<Activity> _started = [];
    private readonly object _gate = new();

    public ActivityCapture(string sourceName)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == sourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity =>
            {
                lock (_gate)
                {
                    _started.Add(activity);
                }
            },
        };

        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>Snapshot of the activities started since this capture was created.</summary>
    public IReadOnlyList<Activity> Started
    {
        get
        {
            lock (_gate)
            {
                return [.. _started];
            }
        }
    }

    /// <summary>
    /// The single activity matching <paramref name="predicate"/>. Filtering (rather than taking the
    /// only activity) keeps the assertion stable when other test classes emit spans on the same
    /// source concurrently.
    /// </summary>
    public Activity? SingleOrDefault(Func<Activity, bool> predicate)
        => Started.SingleOrDefault(predicate);

    public void Dispose() => _listener.Dispose();
}
