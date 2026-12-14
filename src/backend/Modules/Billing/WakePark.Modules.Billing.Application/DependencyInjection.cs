using Microsoft.Extensions.DependencyInjection;

using WakePark.BuildingBlocks.Application.Messaging;
using WakePark.Modules.Billing.Application.Admin;
using WakePark.Modules.Billing.Application.Customers;
using WakePark.Modules.Billing.Application.Invoices;
using WakePark.Modules.Billing.Application.Orders;
using WakePark.Modules.Billing.Application.Payments;
using WakePark.Modules.Billing.Contracts;

namespace WakePark.Modules.Billing.Application;

/// <summary>Registrace aplikační vrstvy modulu Billing.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddBillingApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped<ICommandHandler<PlaceOrderCommand, PlacedOrderDto>, PlaceOrderCommandHandler>();
        services.AddScoped<IQueryHandler<GetOrderQuery, OrderDto?>, GetOrderQueryHandler>();
        services.AddScoped<IOrderDirectory, OrderDirectory>();
        services.AddScoped<IQueryHandler<FindCompanyQuery, CompanyDto?>, FindCompanyQueryHandler>();
        services.AddScoped<ICommandHandler<ProcessUnpaidOrdersCommand, UnpaidOrdersResult>, ProcessUnpaidOrdersCommandHandler>();
        services.AddScoped<IInvoiceDirectory, InvoiceDirectory>();
        services.AddScoped<ICommandHandler<SyncBankTransactionsCommand, BankSyncResult>, SyncBankTransactionsCommandHandler>();

        // Přehled objednávek v backoffice (ADR 0012)
        services.AddScoped<IQueryHandler<GetOrdersAdminQuery, OrderListDto>, GetOrdersAdminQueryHandler>();
        services.AddScoped<IQueryHandler<GetOrderAdminQuery, OrderAdminDetailDto>, GetOrderAdminQueryHandler>();
        services.AddScoped<IQueryHandler<GetUnmatchedPaymentsQuery, IReadOnlyList<UnmatchedPaymentDto>>, GetUnmatchedPaymentsQueryHandler>();
        services.AddScoped<IQueryHandler<GetSalesSummaryQuery, SalesSummaryDto>, GetSalesSummaryQueryHandler>();

        // Export vydaných dokladů (ADR 0016)
        services.AddScoped<IQueryHandler<ExportInvoicesQuery, InvoiceExportFile>, ExportInvoicesQueryHandler>();

        // Ruční vyřízení plateb (ADR 0015)
        services.AddScoped<IQueryHandler<GetPaymentCandidatesQuery, IReadOnlyList<PaymentCandidateDto>>, GetPaymentCandidatesQueryHandler>();
        services.AddScoped<ICommandHandler<MatchPaymentCommand, MatchedPaymentDto>, MatchPaymentCommandHandler>();
        services.AddScoped<ICommandHandler<DismissPaymentCommand, bool>, DismissPaymentCommandHandler>();

        return services;
    }
}
