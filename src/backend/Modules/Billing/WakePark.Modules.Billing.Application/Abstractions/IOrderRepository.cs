using WakePark.BuildingBlocks.Application.Abstractions;
using WakePark.Modules.Billing.Domain.Orders;

namespace WakePark.Modules.Billing.Application.Abstractions;

public interface IOrderRepository
{
    void Add(Order order);

    Task<Order?> GetByAccessTokenAsync(string accessToken, CancellationToken cancellationToken = default);

    Task<Order?> GetByNumberAsync(Guid enterpriseId, long number, CancellationToken cancellationToken = default);

    /// <summary>
    /// Objednávky provozovatele pro backoffice, nejnovější první, s položkami. <paramref name="search"/>
    /// hledá v čísle objednávky, jménu, e-mailu a názvu firmy (bez ohledu na velikost písmen).
    /// </summary>
    Task<(IReadOnlyList<Order> Orders, int Total)> SearchAsync(
        Guid enterpriseId,
        OrderStatus? status,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Součty zaplacených objednávek provozovatele s datem zaplacení v [<paramref name="fromUtc"/>,
    /// <paramref name="toUtc"/>), po měnách. Sčítá databáze — objednávek můžou být tisíce.
    /// </summary>
    Task<IReadOnlyList<PaidTotals>> GetPaidTotalsAsync(
        Guid enterpriseId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Nezaplacené objednávky založené před daným okamžikem.</summary>
    Task<IReadOnlyList<Order>> GetAwaitingPaymentPlacedBeforeAsync(DateTimeOffset placedBeforeUtc, CancellationToken cancellationToken = default);
}

/// <summary>Součet zaplacených objednávek v jedné měně.</summary>
public sealed record PaidTotals(string Currency, int Orders, decimal TotalGross, decimal TotalVat, decimal TotalNet);

/// <summary>
/// Přiděluje pořadí v číselné řadě objednávek. Musí být atomické — dvě objednávky ve stejnou
/// chvíli nesmí dostat stejné číslo. Mezery (objednávka, která se nakonec neuloží) nevadí.
/// </summary>
public interface IOrderNumberAllocator
{
    Task<long> NextSequenceAsync(Guid enterpriseId, int year, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IUnitOfWork" />
/// <remarks>Vlastní rozhraní pro každý modul — sdílené by v jednom DI kontejneru přepsal poslední modul.</remarks>
public interface IBillingUnitOfWork : IUnitOfWork
{
    /// <summary>
    /// Provede práci a uloží změny v jedné databázové transakci. Potřeba tam, kde se kromě
    /// <c>SaveChanges</c> zamyká i čítač (číslo daňového dokladu).
    /// </summary>
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);
}
