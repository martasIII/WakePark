using NSubstitute;

using Shouldly;

using WakePark.BuildingBlocks.Application.Abstractions;
using WakePark.BuildingBlocks.Domain;
using WakePark.Modules.Billing.Application;
using WakePark.Modules.Billing.Application.Abstractions;
using WakePark.Modules.Billing.Application.Payments;
using WakePark.Modules.Billing.Contracts;
using WakePark.Modules.Billing.Domain.Customers;
using WakePark.Modules.Billing.Domain.Invoices;
using WakePark.Modules.Billing.Domain.Orders;
using WakePark.Modules.Billing.Domain.Payments;

namespace WakePark.Modules.Billing.UnitTests;

/// <summary>
/// Ruční vyřízení plateb v backoffice (ADR 0015): platba se špatným VS (třeba přes Wise s VS 0)
/// zaplatí objednávku stejně jako automatické párování — ale jen za přesnou částku.
/// </summary>
public sealed class ManualPaymentsTests
{
    private static readonly Guid EnterpriseId = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    private static readonly BillingOptions Options = new()
    {
        Seller = new SellerOptions
        {
            Name = "Wake Park s.r.o.",
            CompanyId = "06633633",
            VatId = "CZ06633633",
            Address = "Pavlovská 585/1, 162 00 Praha 6",
            Registration = "C 285893 vedená u Městského soudu v Praze",
        },
    };

    [Fact]
    public void Vyrazenou_platbu_jde_rucne_sparovat()
    {
        BankTransaction payment = Ignored(1990m);
        Guid orderId = Guid.CreateVersion7();

        payment.MatchManually(orderId, "Martin", Now);

        payment.Status.ShouldBe(BankTransactionStatus.Matched);
        payment.OrderId.ShouldBe(orderId);
        payment.Note.ShouldBe("Ručně spárováno (Martin).");
    }

    [Fact]
    public void Sparovanou_ani_cekajici_platbu_rucne_sparovat_nejde()
    {
        BankTransaction matched = Received(1990m, "261027");
        matched.MarkMatched(Guid.CreateVersion7(), Now);
        BankTransaction waiting = Received(1990m, "261027");

        Should.Throw<DomainException>(() => matched.MatchManually(Guid.CreateVersion7(), "Martin", Now));
        Should.Throw<DomainException>(() => waiting.MatchManually(Guid.CreateVersion7(), "Martin", Now));
    }

    [Fact]
    public void Vyrazena_platba_zapomene_platce_a_jde_vyradit_jen_jednou()
    {
        BankTransaction payment = Received(1m, "261001");
        payment.MarkUnmatched("Nedoplatek", Now);

        payment.Dismiss("Martin", Now);

        payment.Status.ShouldBe(BankTransactionStatus.Ignored);
        payment.Note.ShouldBe("Vyřazeno ručně (Martin).");
        (payment.CounterpartyName, payment.CounterpartyAccount, payment.Message).ShouldBe((null, null, null));
        Should.Throw<DomainException>(() => payment.Dismiss("Martin", Now));
    }

    [Fact]
    public async Task Platba_se_spatnym_VS_zaplati_objednavku_a_vystavi_doklad()
    {
        Order order = PlaceOrder(1990m);
        BankTransaction payment = Ignored(1990m);
        Handler handler = new(order, payment);

        MatchedPaymentDto result = await handler.MatchAsync();

        order.Status.ShouldBe(OrderStatus.Paid);
        order.PaidByBankTransactionId.ShouldBe(payment.Id);
        payment.Status.ShouldBe(BankTransactionStatus.Matched);
        payment.OrderId.ShouldBe(order.Id);
        handler.Issued.ShouldNotBeNull();
        handler.Issued!.TaxableSupplyOn.ShouldBe(payment.BookedOn, "DUZP = den připsání platby, ne den ručního spárování");
        result.ShouldBe(new MatchedPaymentDto(order.Number, handler.Issued.Number));
    }

    [Fact]
    public async Task Zrusenou_objednavku_pozdni_platba_taky_zaplati()
    {
        Order order = PlaceOrder(1990m);
        order.CancelUnpaid(Now.AddDays(10)).ShouldBeTrue();
        Handler handler = new(order, Ignored(1990m));

        await handler.MatchAsync();

        order.Status.ShouldBe(OrderStatus.Paid);
    }

    [Theory]
    [InlineData(1980)]
    [InlineData(2000)]
    public async Task Jina_castka_objednavku_nezaplati(int amount)
    {
        Order order = PlaceOrder(1990m);
        BankTransaction payment = Ignored(amount);

        await Should.ThrowAsync<DomainException>(() => new Handler(order, payment).MatchAsync());

        order.Status.ShouldBe(OrderStatus.AwaitingPayment);
        payment.Status.ShouldBe(BankTransactionStatus.Ignored);
    }

    [Fact]
    public async Task Zaplacenou_objednavku_druha_platba_nezaplati()
    {
        Order order = PlaceOrder(1990m);
        order.MarkPaid(Now, Guid.CreateVersion7());
        BankTransaction payment = Ignored(1990m);

        await Should.ThrowAsync<DomainException>(() => new Handler(order, payment).MatchAsync());

        payment.Status.ShouldBe(BankTransactionStatus.Ignored);
    }

    private static BankTransaction Received(decimal amount, string? variableSymbol) =>
        BankTransaction.Receive(EnterpriseId, new BankTransactionData(
            Guid.NewGuid().ToString(), new DateOnly(2026, 12, 8), amount, "CZK", variableSymbol,
            "2554930102/2600", "WISE EUROPE SA", "/Dmytro Zinchenko/261027"));

    /// <summary>Platba přes Wise s VS 0 — synchronizace ji vyřadí jako „mimo e-shop“.</summary>
    private static BankTransaction Ignored(decimal amount)
    {
        BankTransaction payment = Received(amount, "0");
        payment.MarkIgnored("VS není číslo objednávky e-shopu.", Now);
        return payment;
    }

    private static Order PlaceOrder(decimal price) =>
        Order.Place(
            EnterpriseId,
            261027,
            new string('a', Order.AccessTokenLength),
            CustomerContact.Create("Dima", "dima@example.cz"),
            "cs",
            "CZK",
            [new OrderLineDraft(Guid.CreateVersion7(), "voucher-3", "Voucher pro tři", "Voucher pro tři", 1, price, 12m)],
            new DateTimeOffset(2026, 12, 7, 19, 11, 0, TimeSpan.Zero),
            TimeSpan.FromDays(3));

    private sealed class Handler
    {
        private readonly MatchPaymentCommandHandler _handler;
        private readonly long _orderNumber;
        private readonly Guid _paymentId;

        public Handler(Order order, BankTransaction payment)
        {
            _orderNumber = order.Number;
            _paymentId = payment.Id;

            IOrderRepository orders = Substitute.For<IOrderRepository>();
            orders.GetByNumberAsync(EnterpriseId, order.Number, Arg.Any<CancellationToken>()).Returns(order);
            IBankTransactionRepository transactions = Substitute.For<IBankTransactionRepository>();
            transactions.GetForUpdateAsync(EnterpriseId, payment.Id, Arg.Any<CancellationToken>()).Returns(payment);
            IInvoiceRepository invoices = Substitute.For<IInvoiceRepository>();
            invoices.When(i => i.Add(Arg.Any<Invoice>())).Do(call => Issued = call.Arg<Invoice>());
            IInvoiceNumberAllocator numbers = Substitute.For<IInvoiceNumberAllocator>();
            numbers.NextSequenceAsync(EnterpriseId, 2026, Arg.Any<CancellationToken>()).Returns(7L);
            IBillingUnitOfWork unitOfWork = Substitute.For<IBillingUnitOfWork>();
            unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>())
                .Returns(call => call.Arg<Func<CancellationToken, Task>>()(CancellationToken.None));
            ITenantContext tenant = Substitute.For<ITenantContext>();
            tenant.EnterpriseId.Returns(EnterpriseId);
            ICurrentUser user = Substitute.For<ICurrentUser>();
            user.DisplayName.Returns("Martin");
            IClock clock = Substitute.For<IClock>();
            clock.UtcNow.Returns(Now);

            _handler = new MatchPaymentCommandHandler(orders, transactions, invoices, numbers, unitOfWork, tenant, user, clock, Options);
        }

        public Invoice? Issued { get; private set; }

        public Task<MatchedPaymentDto> MatchAsync() =>
            _handler.HandleAsync(new MatchPaymentCommand(_orderNumber, _paymentId), TestContext.Current.CancellationToken);
    }
}
