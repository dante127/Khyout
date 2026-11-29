using System.Data;
using Khyout.Application.Abstractions;
using Khyout.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Khyout.Infrastructure.Persistence;

/// <summary>
/// Transactional execution over <see cref="AppDbContext"/>.
/// </summary>
/// <remarks>
/// On PostgreSQL the serialization uses <c>pg_advisory_xact_lock</c>, which is released
/// automatically when the transaction ends (commit or rollback) — no lock can leak if the action
/// throws. The lock is taken <em>before</em> the action reads, so every competing caller sees the
/// state left by the previous one rather than a stale snapshot.
///
/// SQLite has no advisory locks; it serializes writers through a single write lock, so the
/// transaction alone provides the guarantee there (development and test hosts only).
/// </remarks>
public sealed class TransactionalExecutor(AppDbContext db) : ITransactionalExecutor
{
    public async Task<T> ExecuteSerializedAsync<T>(
        string lockKey,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        // Nested calls would deadlock on their own advisory lock; join the ambient transaction.
        if (db.Database.CurrentTransaction is not null)
        {
            return await RunAsync(action, cancellationToken);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            cancellationToken);

        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
                cancellationToken);
        }

        var result = await RunAsync(action, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// A row changed under us (e.g. the expiry job raced an accept): surface it as a client conflict
    /// rather than an internal error, so the caller can reload and retry.
    /// </summary>
    private static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainRuleException(
                "concurrent_update",
                "This record changed while you were working. Reload and try again.");
        }
    }
}
