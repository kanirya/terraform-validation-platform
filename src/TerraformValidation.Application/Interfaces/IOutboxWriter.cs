using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Writes outbox messages transactionally. The enqueued row is enlisted in the current EF Core
/// change-tracker/transaction and is persisted if and only if the enclosing
/// <c>SaveChanges</c>/transaction commits, making the event atomic with the state change it
/// accompanies (Requirements 6.1, 6.2).
/// </summary>
public interface IOutboxWriter
{
    /// <summary>
    /// Enlists an outbox row in the CURRENT EF Core transaction/change-tracker. The row is
    /// persisted iff the enclosing SaveChanges/transaction commits.
    /// </summary>
    void Enqueue(OutboxMessage message);
}
