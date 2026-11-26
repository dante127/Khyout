namespace Khyout.Application.Abstractions;

/// <summary>
/// Runs a unit of work inside a database transaction, optionally serialized against other
/// executions sharing the same <c>lockKey</c>.
/// </summary>
/// <remarks>
/// Used where a state transition must be decided from a consistent read and written exactly once —
/// accepting a quotation is the motivating case. Two concurrent accepts otherwise both read
/// <c>Status = Submitted</c> and both award the RFQ.
/// </remarks>
public interface ITransactionalExecutor
{
    Task<T> ExecuteSerializedAsync<T>(
        string lockKey,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default);
}
