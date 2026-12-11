using System.Globalization;

using WakePark.BuildingBlocks.Application;
using WakePark.BuildingBlocks.Application.Abstractions;
using WakePark.BuildingBlocks.Application.Messaging;
using WakePark.BuildingBlocks.Domain;
using WakePark.Modules.Billing.Application.Abstractions;
using WakePark.Modules.Billing.Application.Admin;
using WakePark.Modules.Billing.Contracts;
using WakePark.Modules.Billing.Domain.Invoices;
using WakePark.Modules.Billing.Domain.Orders;
using WakePark.Modules.Billing.Domain.Payments;

namespace WakePark.Modules.Billing.Application.Payments;

// Ruční vyřízení plateb v backoffice (ADR 0015). Automaticky se páruje jen jistota
// (VS + přesná částka, ADR 0006); co nesedí, vyřídí člověk — ale pořád jen za přesnou částku.

/// <summary>Zaplacení objednávky platbou — společné pro automatické i ruční párování.</summary>
internal static class OrderSettlement
{
    /// <summary>
    /// Objednávka je zaplacená a dostane daňový doklad. Musí běžet v transakci
    /// (<see cref="IBillingUnitOfWork.ExecuteInTransactionAsync"/>) — přiděluje číslo dokladu.
    /// Pohyb si označí volající (automaticky / ručně). <c>today</c> = dnešek v čase provozovatele.
    /// </summary>
    public static async Task<Invoice> PayAsync(
        Order order,
        BankTransaction transaction,
        IInvoiceRepository invoices,
        IInvoiceNumberAllocator invoiceNumbers,
        BillingOptions options,
        DateOnly today,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        order.MarkPaid(nowUtc, transaction.Id);

        Invoice invoice = Invoice.Issue(
            order,
            new InvoiceParty(options.Seller.Name, options.Seller.CompanyId, options.Seller.VatId, options.Seller.Address, options.Seller.Registration),
            today.Year,
            await invoiceNumbers.NextSequenceAsync(order.EnterpriseId, today.Year, cancellationToken).ConfigureAwait(false),
            // Kolem půlnoci může banka zaúčtovat „zítra“ — doklad nesmí být vystaven před DUZP.
            issuedOn: transaction.BookedOn > today ? transaction.BookedOn : today,
            taxableSupplyOn: transaction.BookedOn);
        invoices.Add(invoice);
        return invoice;
    }

    public static DateOnly Today(DateTimeOffset nowUtc, BillingOptions options) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, TimeZoneInfo.FindSystemTimeZoneById(options.TimeZoneId)).DateTime);
}

/// <summary>Platby, kterými jde objednávku ručně zaplatit.</summary>
public sealed record GetPaymentCandidatesQuery(long OrderNumber) : IQuery<IReadOnlyList<PaymentCandidateDto>>;

/// <summary>Objednávka je zaplacená touto platbou (špatný nebo chybějící VS).</summary>
public sealed record MatchPaymentCommand(long OrderNumber, Guid BankTransactionId) : ICommand<MatchedPaymentDto>;

/// <summary>Platba k ručnímu vyřízení se e-shopu netýká — zmizí ze seznamu.</summary>
public sealed record DismissPaymentCommand(Guid BankTransactionId) : ICommand<bool>;

internal sealed class GetPaymentCandidatesQueryHandler(
    IOrderRepository orders,
    IBankTransactionRepository bankTransactions,
    ITenantContext tenant,
    BillingOptions options)
    : IQueryHandler<GetPaymentCandidatesQuery, IReadOnlyList<PaymentCandidateDto>>
{
    public const int Limit = 20;

    public async Task<IReadOnlyList<PaymentCandidateDto>> HandleAsync(GetPaymentCandidatesQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        Guid enterpriseId = OrdersAdmin.EnterpriseOf(tenant);

        Order order = await orders.GetByNumberAsync(enterpriseId, query.OrderNumber, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException($"Objednávka {query.OrderNumber} neexistuje.");

        if (order.Status == OrderStatus.Paid)
        {
            return [];
        }

        // Platba nemůže přijít dřív než objednávka. Den navíc kvůli půlnoci (čas provozovatele
        // vs. datum zaúčtování v bance) — vybírá stejně člověk a částka musí sedět přesně.
        DateOnly placedOn = OrderSettlement.Today(order.PlacedAtUtc, options).AddDays(-1);

        IReadOnlyList<BankTransaction> candidates = await bankTransactions
            .GetMatchCandidatesAsync(enterpriseId, order.TotalGross, order.Currency, placedOn, Limit, cancellationToken)
            .ConfigureAwait(false);

        return [.. candidates.Select(t => new PaymentCandidateDto(
            t.Id, t.BookedOn, t.Amount, t.Currency, t.VariableSymbol, t.CounterpartyAccount, t.CounterpartyName, t.Message, t.Status.ToString()))];
    }
}

internal sealed class MatchPaymentCommandHandler(
    IOrderRepository orders,
    IBankTransactionRepository bankTransactions,
    IInvoiceRepository invoices,
    IInvoiceNumberAllocator invoiceNumbers,
    IBillingUnitOfWork unitOfWork,
    ITenantContext tenant,
    ICurrentUser currentUser,
    IClock clock,
    BillingOptions options)
    : ICommandHandler<MatchPaymentCommand, MatchedPaymentDto>
{
    public async Task<MatchedPaymentDto> HandleAsync(MatchPaymentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Guid enterpriseId = OrdersAdmin.EnterpriseOf(tenant);
        DateTimeOffset now = clock.UtcNow;
        Invoice? invoice = null;

        await unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            Order order = await orders.GetByNumberAsync(enterpriseId, command.OrderNumber, ct).ConfigureAwait(false)
                ?? throw new NotFoundException($"Objednávka {command.OrderNumber} neexistuje.");
            BankTransaction transaction = await bankTransactions.GetForUpdateAsync(enterpriseId, command.BankTransactionId, ct).ConfigureAwait(false)
                ?? throw new NotFoundException("Platba neexistuje.");

            if (order.Status == OrderStatus.Paid)
            {
                throw new DomainException("order.already_paid", $"Objednávka {order.Number} už je zaplacená.");
            }

            // Jen přesná částka: voucher za jiné peníze by neměl vzniknout jedním kliknutím.
            if (transaction.Amount != order.TotalGross
                || !string.Equals(transaction.Currency, order.Currency, StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainException(
                    "payment.amount_mismatch",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Platba {transaction.Amount:0.00} {transaction.Currency} nesedí na objednávku {order.TotalGross:0.00} {order.Currency}."));
            }

            transaction.MatchManually(order.Id, currentUser.DisplayName ?? "neznámý uživatel", now);
            invoice = await OrderSettlement
                .PayAsync(order, transaction, invoices, invoiceNumbers, options, OrderSettlement.Today(now, options), now, ct)
                .ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        return new MatchedPaymentDto(command.OrderNumber, invoice!.Number);
    }
}

internal sealed class DismissPaymentCommandHandler(
    IBankTransactionRepository bankTransactions,
    IBillingUnitOfWork unitOfWork,
    ITenantContext tenant,
    ICurrentUser currentUser,
    IClock clock)
    : ICommandHandler<DismissPaymentCommand, bool>
{
    public async Task<bool> HandleAsync(DismissPaymentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Guid enterpriseId = OrdersAdmin.EnterpriseOf(tenant);

        BankTransaction transaction = await bankTransactions.GetForUpdateAsync(enterpriseId, command.BankTransactionId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("Platba neexistuje.");

        transaction.Dismiss(currentUser.DisplayName ?? "neznámý uživatel", clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
