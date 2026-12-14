using Microsoft.EntityFrameworkCore;

using WakePark.Modules.Billing.Application.Abstractions;
using WakePark.Modules.Billing.Domain.Invoices;
using WakePark.Modules.Billing.Domain.Orders;

namespace WakePark.Modules.Billing.Infrastructure.Persistence.Repositories;

internal sealed class OrderRepository(BillingDbContext dbContext) : IOrderRepository
{
    public void Add(Order order) => dbContext.Orders.Add(order);

    public Task<Order?> GetByAccessTokenAsync(string accessToken, CancellationToken cancellationToken = default) =>
        dbContext.Orders
            .Include(o => o.Lines)
            .FirstOrDefaultAsync(o => o.AccessToken == accessToken, cancellationToken);

    public Task<Order?> GetByNumberAsync(Guid enterpriseId, long number, CancellationToken cancellationToken = default) =>
        dbContext.Orders
            .Include(o => o.Lines)
            .FirstOrDefaultAsync(o => o.EnterpriseId == enterpriseId && o.Number == number, cancellationToken);

    public async Task<(IReadOnlyList<Order> Orders, int Total)> SearchAsync(
        Guid enterpriseId,
        OrderStatus? status,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Order> query = dbContext.Orders.AsNoTracking().Where(o => o.EnterpriseId == enterpriseId);

        if (status is { } wanted)
        {
            query = query.Where(o => o.Status == wanted);
        }

        if (search?.Trim() is { Length: > 0 } text)
        {
            // Číslo objednávky přesně, ostatní jako „obsahuje“ bez ohledu na velikost písmen.
            // Znaky %, _ a \ v hledaném textu jsou pro ILIKE zástupné — escapují se.
            string escaped = text
                .Replace(@"\", @"\\", StringComparison.Ordinal)
                .Replace("%", @"\%", StringComparison.Ordinal)
                .Replace("_", @"\_", StringComparison.Ordinal);
            string pattern = $"%{escaped}%";
            bool isNumber = long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long number);
            query = query.Where(o =>
                (isNumber && o.Number == number)
                || EF.Functions.ILike(o.Customer.Name, pattern)
                || EF.Functions.ILike(o.Customer.Email, pattern)
                || (o.Customer.CompanyName != null && EF.Functions.ILike(o.Customer.CompanyName, pattern)));
        }

        int total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        List<Order> orders = await query
            .Include(o => o.Lines)
            .OrderByDescending(o => o.PlacedAtUtc)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return (orders, total);
    }

    public async Task<IReadOnlyList<PaidTotals>> GetPaidTotalsAsync(
        Guid enterpriseId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await dbContext.Orders
            .AsNoTracking()
            .Where(o => o.EnterpriseId == enterpriseId
                && o.Status == OrderStatus.Paid
                && o.PaidAtUtc >= fromUtc
                && o.PaidAtUtc < toUtc)
            .GroupBy(o => o.Currency)
            .Select(g => new PaidTotals(g.Key, g.Count(), g.Sum(o => o.TotalGross), g.Sum(o => o.TotalVat), g.Sum(o => o.TotalNet)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<Order>> GetAwaitingPaymentPlacedBeforeAsync(
        DateTimeOffset placedBeforeUtc,
        CancellationToken cancellationToken = default) =>
        await dbContext.Orders
            .Where(o => o.Status == OrderStatus.AwaitingPayment && o.PlacedAtUtc <= placedBeforeUtc)
            .OrderBy(o => o.PlacedAtUtc)
            .Take(200)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
}

/// <summary>
/// Přidělí další pořadí jedním příkazem: založí čítač pro nový rok, nebo ho zvýší.
/// Postgres při konfliktu zamkne řádek, takže dvě souběžné objednávky dostanou různá čísla
/// bez explicitní transakce a bez zámku v aplikaci.
/// </summary>
/// <remarks>
/// Běží mimo transakci ukládání objednávky. Když se objednávka pak neuloží, číslo propadne —
/// u objednávek mezery nevadí (u daňových dokladů by vadily, ty budou mít vlastní řadu).
/// </remarks>
internal sealed class OrderNumberAllocator(BillingDbContext dbContext) : IOrderNumberAllocator
{
    public async Task<long> NextSequenceAsync(Guid enterpriseId, int year, CancellationToken cancellationToken = default)
    {
        long first = OrderNumber.FirstSequence;

        List<long> allocated = await dbContext.Database
            .SqlQuery<long>($"""
                INSERT INTO billing.order_number_series (enterprise_id, year, last_sequence)
                VALUES ({enterpriseId}, {year}, {first})
                ON CONFLICT (enterprise_id, year)
                DO UPDATE SET last_sequence = order_number_series.last_sequence + 1
                RETURNING last_sequence AS "Value"
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return allocated.Single();
    }
}

/// <summary>
/// Číslo daňového dokladu. Stejný příkaz jako u objednávek, ale volá se uvnitř transakce:
/// řádek čítače zůstane zamčený do potvrzení (další doklad počká) a při chybě se změna
/// čítače vrátí spolu s dokladem — řada je bez mezer, jak to vyžaduje zákon o DPH.
/// </summary>
internal sealed class InvoiceNumberAllocator(BillingDbContext dbContext) : IInvoiceNumberAllocator
{
    public async Task<long> NextSequenceAsync(Guid enterpriseId, int year, CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Číslo daňového dokladu se smí přidělit jen uvnitř transakce.");
        }

        List<long> allocated = await dbContext.Database
            .SqlQuery<long>($"""
                INSERT INTO billing.invoice_number_series (enterprise_id, year, last_sequence)
                VALUES ({enterpriseId}, {year}, 1)
                ON CONFLICT (enterprise_id, year)
                DO UPDATE SET last_sequence = invoice_number_series.last_sequence + 1
                RETURNING last_sequence AS "Value"
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return allocated.Single();
    }
}

internal sealed class InvoiceRepository(BillingDbContext dbContext) : IInvoiceRepository
{
    public void Add(Invoice invoice) => dbContext.Invoices.Add(invoice);

    public Task<Invoice?> GetByOrderAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        dbContext.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.OrderId == orderId, cancellationToken);

    public async Task<IReadOnlyList<Invoice>> ListByTaxableSupplyAsync(
        Guid enterpriseId, DateOnly firstDay, DateOnly lastDay, CancellationToken cancellationToken = default) =>
        await dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.EnterpriseId == enterpriseId && i.TaxableSupplyOn >= firstDay && i.TaxableSupplyOn <= lastDay)
            .OrderBy(i => i.Year)
            .ThenBy(i => i.Sequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
}
