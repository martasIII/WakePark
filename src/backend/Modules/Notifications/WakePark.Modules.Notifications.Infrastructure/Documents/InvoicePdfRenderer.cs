using WakePark.Modules.Billing.Contracts;
using WakePark.Modules.Notifications.Application.Abstractions;

namespace WakePark.Modules.Notifications.Infrastructure.Documents;

/// <summary>PDF dokladu pro export v Billingu (ADR 0016) — totéž PDF, které jde zákazníkovi e-mailem.</summary>
internal sealed class InvoicePdfRenderer(IDocumentRenderer documents) : IInvoicePdfRenderer
{
    public byte[] Render(InvoiceDto invoice) => documents.InvoicePdf(invoice);
}
