using WakePark.Modules.Billing.Domain.Payments;

namespace WakePark.Modules.Billing.Application.Abstractions;

public interface IBankTransactionRepository
{
    /// <summary>Které z daných Id pohybů už v inboxu jsou.</summary>
    Task<IReadOnlySet<string>> GetKnownExternalIdsAsync(
        Guid enterpriseId,
        IReadOnlyCollection<string> externalIds,
        CancellationToken cancellationToken = default);

    /// <summary>Pohyby, které čekají na párování.</summary>
    Task<IReadOnlyList<BankTransaction>> GetReceivedAsync(Guid enterpriseId, CancellationToken cancellationToken = default);

    Task<BankTransaction?> GetAsync(Guid enterpriseId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Pohyby k ručnímu vyřízení (<see cref="BankTransactionStatus.Unmatched"/>), nejnovější první.</summary>
    Task<IReadOnlyList<BankTransaction>> GetUnmatchedAsync(Guid enterpriseId, int take, CancellationToken cancellationToken = default);

    /// <summary>Pohyb ke změně (sledovaný) — pro ruční spárování a vyřazení.</summary>
    Task<BankTransaction?> GetForUpdateAsync(Guid enterpriseId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Kandidáti na ruční spárování: <see cref="BankTransactionStatus.Unmatched"/> nebo
    /// <see cref="BankTransactionStatus.Ignored"/>, přesná částka a měna, zaúčtované nejdřív
    /// <paramref name="bookedFrom"/>. Nejnovější první.
    /// </summary>
    Task<IReadOnlyList<BankTransaction>> GetMatchCandidatesAsync(
        Guid enterpriseId,
        decimal amount,
        string currency,
        DateOnly bookedFrom,
        int take,
        CancellationToken cancellationToken = default);

    void Add(BankTransaction transaction);
}

/// <summary>Zdroj příchozích pohybů z banky (Fio API).</summary>
public interface IBankStatementSource
{
    /// <summary>Příchozí pohyby zaúčtované v daném období (včetně obou dnů).</summary>
    Task<IReadOnlyList<BankTransactionData>> GetIncomingAsync(
        DateOnly firstDay,
        DateOnly lastDay,
        CancellationToken cancellationToken = default);
}
