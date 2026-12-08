using NSubstitute;

using Shouldly;

using WakePark.BuildingBlocks.Application.Abstractions;
using WakePark.Modules.Billing.Application;
using WakePark.Modules.Billing.Application.Abstractions;
using WakePark.Modules.Billing.Application.Admin;
using WakePark.Modules.Billing.Contracts;

namespace WakePark.Modules.Billing.UnitTests;

/// <summary>Tržby za letošní rok v backoffice: hranice roku v čase provozovatele (Praha).</summary>
public sealed class SalesSummaryTests
{
    private static readonly Guid EnterpriseId = Guid.CreateVersion7();

    [Fact]
    public async Task Rok_zacina_o_pulnoci_prazskeho_casu()
    {
        (SalesSummaryDto summary, DateTimeOffset from, DateTimeOffset to) =
            await RunAsync(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));

        summary.Year.ShouldBe(2026);
        from.ShouldBe(new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.Zero));
        to.ShouldBe(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Silvestr_po_23_hodine_UTC_uz_je_v_Praze_novy_rok() =>
        (await RunAsync(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero))).Summary.Year.ShouldBe(2027);

    [Fact]
    public async Task Soucty_z_databaze_projdou_po_menach()
    {
        PaidTotals czk = new("CZK", 3, 4970m, 532.5m, 4437.5m);

        (SalesSummaryDto summary, _, _) = await RunAsync(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), [czk]);

        summary.Totals.ShouldBe([new SalesTotalDto("CZK", 3, 4970m, 532.5m, 4437.5m)]);
    }

    private static async Task<(SalesSummaryDto Summary, DateTimeOffset From, DateTimeOffset To)> RunAsync(
        DateTimeOffset now, IReadOnlyList<PaidTotals>? totals = null)
    {
        DateTimeOffset from = default, to = default;
        IOrderRepository orders = Substitute.For<IOrderRepository>();
        orders.GetPaidTotalsAsync(EnterpriseId, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                from = call.ArgAt<DateTimeOffset>(1);
                to = call.ArgAt<DateTimeOffset>(2);
                return totals ?? [];
            });
        ITenantContext tenant = Substitute.For<ITenantContext>();
        tenant.EnterpriseId.Returns(EnterpriseId);
        IClock clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        SalesSummaryDto summary = await new GetSalesSummaryQueryHandler(orders, tenant, clock, new BillingOptions())
            .HandleAsync(new GetSalesSummaryQuery(), TestContext.Current.CancellationToken);
        return (summary, from, to);
    }
}
