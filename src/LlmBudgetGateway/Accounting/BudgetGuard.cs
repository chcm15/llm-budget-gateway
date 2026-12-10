using LlmBudgetGateway.Budgets;

namespace LlmBudgetGateway.Accounting;

public enum BudgetVerdict
{
    Allowed,
    Exhausted,
    InsufficientForRequest,
}

public sealed record BudgetCheck(BudgetVerdict Verdict, long SpentMicros, long AvailableMicros, long BudgetMicros);

/// <summary>
/// Pre-call check. A request is allowed only if its worst-case cost (estimated input plus max output tokens)
/// fits in what is left this month. That worst case stays reserved until the real cost is recorded, so
/// concurrent requests cannot pass the ceiling together. Reservations live in memory: one instance only.
/// </summary>
public sealed class BudgetGuard(UsageLedger ledger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, long> _reservedMicros = [];

    public async Task<BudgetCheck> TryReserveAsync(KeyBudget key, string month, long maxCostMicros, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var budget = CostCalculator.ToMicros(key.MonthlyBudgetUsd);
            var spent = (await ledger.GetMonthAsync(key.Name, month, ct)).CostMicros;
            var available = budget - spent - _reservedMicros.GetValueOrDefault(key.Name);

            if (spent >= budget)
                return new BudgetCheck(BudgetVerdict.Exhausted, spent, 0, budget);

            if (maxCostMicros > available)
                return new BudgetCheck(BudgetVerdict.InsufficientForRequest, spent, Math.Max(available, 0), budget);

            _reservedMicros[key.Name] = _reservedMicros.GetValueOrDefault(key.Name) + maxCostMicros;
            return new BudgetCheck(BudgetVerdict.Allowed, spent, available, budget);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Records the real cost, frees the reservation and returns the month total after this request.</summary>
    public async Task<long> CommitAsync(KeyBudget key, long reservedMicros, UsageEntry entry)
    {
        // No cancellation here: once a provider has answered, the cost must be recorded even if the client left.
        await _gate.WaitAsync();
        try
        {
            try
            {
                await ledger.RecordAsync(entry);
            }
            finally
            {
                Free(key.Name, reservedMicros);
            }

            return (await ledger.GetMonthAsync(key.Name, entry.Month)).CostMicros;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CancelAsync(KeyBudget key, long reservedMicros)
    {
        await _gate.WaitAsync();
        try
        {
            Free(key.Name, reservedMicros);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Free(string keyName, long micros)
    {
        var left = _reservedMicros.GetValueOrDefault(keyName) - micros;
        if (left > 0)
            _reservedMicros[keyName] = left;
        else
            _reservedMicros.Remove(keyName);
    }
}
