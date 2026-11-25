using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 8: Session Lifecycle and Concurrency Cap
///
/// For any interleaved sequence of connect and disconnect operations for a user, the number of
/// active PTY_Sessions for that user SHALL never exceed the configured maximum, any connect that
/// would exceed the maximum SHALL be rejected, and after all connections are closed the active
/// session count for that user SHALL return to zero (no leaked sessions).
///
/// Component under test: <see cref="PtySessionRegistry"/>
/// (<see cref="PtySessionRegistry.Register"/>, <see cref="PtySessionRegistry.Remove"/>,
/// <see cref="PtySessionRegistry.ActiveSessionCount"/>).
///
/// Validates: Requirements 3.6, 4.7
/// </summary>
public class SessionLifecycleConcurrencyCapPropertyTests
{
    /// <summary>A minimal fake PTY session carrying only a unique <see cref="SessionId"/>.</summary>
    private sealed class FakePtySession : IPtySession
    {
        public Guid SessionId { get; } = Guid.NewGuid();

        public ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct) =>
            ValueTask.CompletedTask;

        public void Resize(int cols, int rows) { }

        public IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAllAsync(CancellationToken ct) =>
            EmptyStream();

#pragma warning disable CS0067 // Event is required by the interface but unused by the fake.
        public event EventHandler? Exited;
#pragma warning restore CS0067

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static async IAsyncEnumerable<ReadOnlyMemory<byte>> EmptyStream()
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    // 0 => connect (Register a new session), 1 => disconnect (Remove one active session).
    private sealed record Op(int Kind, int UserIndex);

    private sealed record Scenario(int Cap, int UserCount, IReadOnlyList<Op> Ops);

    private static Gen<Op> OpGen(int userCount) =>
        Gen.Choose(0, 1).SelectMany(kind =>
            Gen.Choose(0, userCount - 1).Select(u => new Op(kind, u)));

    private static Gen<Scenario> ScenarioGen() =>
        Gen.Choose(1, 5).SelectMany(cap =>
            Gen.Choose(1, 3).SelectMany(userCount =>
                Gen.Choose(0, 40).SelectMany(opCount =>
                    Gen.ListOf(OpGen(userCount), opCount)
                        .Select(ops => new Scenario(cap, userCount, ops.ToArray())))));

    [Property(MaxTest = 200)]
    public Property ActiveCountNeverExceedsCapAndReturnsToZero()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var registry = new PtySessionRegistry();
            var workspaceId = Guid.NewGuid();

            // Stable per-user identities and a model of the session ids we believe are active.
            var users = Enumerable.Range(0, scenario.UserCount)
                .Select(_ => Guid.NewGuid())
                .ToArray();
            var model = users.ToDictionary(u => u, _ => new List<Guid>());

            foreach (var op in scenario.Ops)
            {
                var userId = users[op.UserIndex];
                var before = model[userId].Count;

                if (op.Kind == 0)
                {
                    // Connect: attempt to register a fresh session for the user.
                    var session = new FakePtySession();
                    var atCap = before >= scenario.Cap;
                    var threw = false;

                    try
                    {
                        registry.Register(session, userId, workspaceId, scenario.Cap);
                        model[userId].Add(session.SessionId);
                    }
                    catch (PtySessionLimitExceededException)
                    {
                        threw = true;
                    }

                    // A connect at the cap must be rejected; one below the cap must succeed.
                    if (atCap != threw)
                    {
                        return false;
                    }

                    // A rejected connect must not have increased the tracked count.
                    if (threw && registry.ActiveSessionCount(userId) != before)
                    {
                        return false;
                    }
                }
                else
                {
                    // Disconnect: remove one tracked session if any exist.
                    if (model[userId].Count > 0)
                    {
                        var toRemove = model[userId][0];
                        model[userId].RemoveAt(0);

                        var removed = registry.Remove(toRemove);
                        if (!removed)
                        {
                            return false;
                        }

                        // Removing a tracked session must decrease the count by exactly one.
                        if (registry.ActiveSessionCount(userId) != before - 1)
                        {
                            return false;
                        }
                    }
                }

                // Invariant at every step: the registry count matches the model and never
                // exceeds the cap for any user.
                foreach (var user in users)
                {
                    var count = registry.ActiveSessionCount(user);
                    if (count != model[user].Count || count > scenario.Cap)
                    {
                        return false;
                    }
                }
            }

            // Close all remaining connections; the active count must return to zero for every
            // user with no leaked sessions.
            foreach (var user in users)
            {
                foreach (var sessionId in model[user])
                {
                    registry.Remove(sessionId);
                }
            }

            return users.All(user => registry.ActiveSessionCount(user) == 0);
        });
    }
}
