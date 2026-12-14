using System.Globalization;
using System.IO.Compression;
using System.Text;

using WakePark.BuildingBlocks.Application.Abstractions;
using WakePark.BuildingBlocks.Application.Messaging;
using WakePark.BuildingBlocks.Domain;
using WakePark.Modules.Billing.Application.Abstractions;
using WakePark.Modules.Billing.Application.Admin;
using WakePark.Modules.Billing.Contracts;

namespace WakePark.Modules.Billing.Application.Invoices;

// Export vydaných daňových dokladů pro účetní (ADR 0016): ZIP s PDF každého dokladu
// a přehledem v CSV. Období podle DUZP — podle něj se doklad hlásí v přiznání k DPH.

/// <summary>Doklady s DUZP od–do (obě meze včetně).</summary>
public sealed record ExportInvoicesQuery(DateOnly From, DateOnly To) : IQuery<InvoiceExportFile>;

/// <summary>Hotový ZIP k odeslání prohlížeči.</summary>
public sealed record InvoiceExportFile(string FileName, byte[] Content, int Count);

internal sealed class ExportInvoicesQueryHandler(
    IInvoiceRepository invoices,
    IInvoicePdfRenderer pdf,
    ITenantContext tenant)
    : IQueryHandler<ExportInvoicesQuery, InvoiceExportFile>
{
    /// <summary>Nejdelší období — rok. Delší export by zbytečně dlouho vyráběl PDF.</summary>
    public const int MaxDays = 366;

    public const string SummaryFileName = "prehled.csv";

    public async Task<InvoiceExportFile> HandleAsync(ExportInvoicesQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.To < query.From)
        {
            throw new DomainException("invoice_export.invalid_period", "Konec období je před jeho začátkem.");
        }

        if (query.To.DayNumber - query.From.DayNumber + 1 > MaxDays)
        {
            throw new DomainException("invoice_export.period_too_long", "Exportovat jde nejvýš jeden rok.");
        }

        Guid enterpriseId = OrdersAdmin.EnterpriseOf(tenant);
        IReadOnlyList<InvoiceDto> issued = [.. (await invoices
                .ListByTaxableSupplyAsync(enterpriseId, query.From, query.To, cancellationToken)
                .ConfigureAwait(false))
            .Select(InvoiceDirectory.ToDto)];

        using MemoryStream buffer = new();
        using (ZipArchive zip = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (InvoiceDto invoice in issued)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WriteAsync(zip, $"doklad-{invoice.Number}.pdf", pdf.Render(invoice), cancellationToken).ConfigureAwait(false);
            }

            await WriteAsync(zip, SummaryFileName, InvoiceSummaryCsv.Create(issued), cancellationToken).ConfigureAwait(false);
        }

        return new InvoiceExportFile(FileName(query.From, query.To), buffer.ToArray(), issued.Count);
    }

    /// <summary><c>doklady-2026-11.zip</c> pro celý měsíc, jinak <c>doklady-2026-11-01_2026-11-15.zip</c>.</summary>
    internal static string FileName(DateOnly from, DateOnly to)
    {
        bool wholeMonth = from.Day == 1
            && to.Year == from.Year && to.Month == from.Month
            && to.Day == DateTime.DaysInMonth(to.Year, to.Month);

        return wholeMonth
            ? string.Create(CultureInfo.InvariantCulture, $"doklady-{from:yyyy-MM}.zip")
            : string.Create(CultureInfo.InvariantCulture, $"doklady-{from:yyyy-MM-dd}_{to:yyyy-MM-dd}.zip");
    }

    private static async Task WriteAsync(ZipArchive zip, string name, byte[] content, CancellationToken cancellationToken)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        Stream stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Přehled dokladů pro účetní: středníky, desetinná čárka a UTF-8 s BOM, aby ho český Excel
/// otevřel dvojklikem. Základ a DPH po sazbách (sloupce jen pro sazby, které v období jsou),
/// poslední řádek součet.
/// </summary>
internal static class InvoiceSummaryCsv
{
    private static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs");

    public static byte[] Create(IReadOnlyList<InvoiceDto> invoices)
    {
        decimal[] rates = [.. invoices.SelectMany(i => i.VatRecap).Select(v => v.VatRate).Distinct().OrderByDescending(r => r)];

        StringBuilder csv = new();
        List<string> header = ["Číslo dokladu", "Datum vystavení", "DUZP", "VS", "Odběratel", "IČO", "DIČ", "Měna"];
        foreach (decimal rate in rates)
        {
            header.Add($"Základ {Rate(rate)} %");
            header.Add($"DPH {Rate(rate)} %");
        }

        header.AddRange(["Celkem bez DPH", "DPH celkem", "Celkem s DPH"]);
        Line(csv, header);

        foreach (InvoiceDto invoice in invoices)
        {
            List<string> row =
            [
                invoice.Number,
                Date(invoice.IssuedOn),
                Date(invoice.TaxableSupplyOn),
                invoice.VariableSymbol,
                invoice.Buyer.Name,
                invoice.Buyer.CompanyId ?? string.Empty,
                invoice.Buyer.VatId ?? string.Empty,
                invoice.Currency,
            ];
            foreach (decimal rate in rates)
            {
                InvoiceVatDto? vat = invoice.VatRecap.FirstOrDefault(v => v.VatRate == rate);
                row.Add(vat is null ? string.Empty : Money(vat.Net));
                row.Add(vat is null ? string.Empty : Money(vat.Vat));
            }

            row.AddRange([Money(invoice.TotalNet), Money(invoice.TotalVat), Money(invoice.TotalGross)]);
            Line(csv, row);
        }

        // Součet po měnách (dnes jen CZK).
        foreach (IGrouping<string, InvoiceDto> currency in invoices.GroupBy(i => i.Currency))
        {
            List<string> total = [$"Celkem ({currency.Count()} dokladů)", "", "", "", "", "", "", currency.Key];
            foreach (decimal rate in rates)
            {
                IEnumerable<InvoiceVatDto> vats = currency.SelectMany(i => i.VatRecap).Where(v => v.VatRate == rate);
                total.Add(Money(vats.Sum(v => v.Net)));
                total.Add(Money(vats.Sum(v => v.Vat)));
            }

            total.AddRange([
                Money(currency.Sum(i => i.TotalNet)),
                Money(currency.Sum(i => i.TotalVat)),
                Money(currency.Sum(i => i.TotalGross)),
            ]);
            Line(csv, total);
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
    }

    private static string Rate(decimal rate) => rate.ToString("0.##", Czech);

    private static string Money(decimal amount) => amount.ToString("0.00", Czech);

    private static string Date(DateOnly date) => date.ToString("d. M. yyyy", Czech);

    private static void Line(StringBuilder csv, IEnumerable<string> values) =>
        csv.Append(string.Join(';', values.Select(Escape))).Append("\r\n");

    /// <summary>Uvozovky kolem hodnot se středníkem či uvozovkou; vzorec na začátku (CSV injection) se zneškodní apostrofem.</summary>
    internal static string Escape(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' && !decimal.TryParse(value, NumberStyles.Number, Czech, out _))
        {
            value = "'" + value;
        }

        return value.IndexOfAny([';', '"', '\r', '\n']) >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}
