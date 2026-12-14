using System.IO.Compression;
using System.Text;

using NSubstitute;

using Shouldly;

using WakePark.BuildingBlocks.Application.Abstractions;
using WakePark.BuildingBlocks.Domain;
using WakePark.Modules.Billing.Application.Abstractions;
using WakePark.Modules.Billing.Application.Invoices;
using WakePark.Modules.Billing.Contracts;
using WakePark.Modules.Billing.Domain.Customers;
using WakePark.Modules.Billing.Domain.Invoices;
using WakePark.Modules.Billing.Domain.Orders;

namespace WakePark.Modules.Billing.UnitTests;

/// <summary>Export vydaných dokladů pro účetní (ADR 0016): ZIP s PDF a přehledem v CSV, období podle DUZP.</summary>
public sealed class InvoiceExportTests
{
    private static readonly Guid EnterpriseId = Guid.CreateVersion7();
    private static readonly DateOnly November1 = new(2026, 11, 1);
    private static readonly DateOnly November30 = new(2026, 11, 30);

    [Fact]
    public async Task ZIP_obsahuje_PDF_kazdeho_dokladu_a_prehled()
    {
        Invoice first = Issue(1, "Jana Nováková", null, (1990m, 12m));
        Invoice second = Issue(2, "Firma s.r.o.", "12345679", (990m, 12m), (500m, 21m));

        InvoiceExportFile file = await ExportAsync(November1, November30, first, second);

        file.FileName.ShouldBe("doklady-2026-11.zip");
        file.Count.ShouldBe(2);
        Entries(file).ShouldBe(["doklad-FV_E_2026-000001.pdf", "doklad-FV_E_2026-000002.pdf", "prehled.csv"]);
    }

    [Fact]
    public async Task Prehled_ma_sloupce_po_sazbach_a_soucet()
    {
        Invoice first = Issue(1, "Jana Nováková", null, (1990m, 12m));
        Invoice second = Issue(2, "Firma; s.r.o.", "12345679", (990m, 12m), (500m, 21m));

        string[] lines = Csv(await ExportAsync(November1, November30, first, second));

        lines[0].ShouldBe("Číslo dokladu;Datum vystavení;DUZP;VS;Odběratel;IČO;DIČ;Měna;Základ 21 %;DPH 21 %;Základ 12 %;DPH 12 %;Celkem bez DPH;DPH celkem;Celkem s DPH");
        lines[1].ShouldStartWith("FV_E_2026-000001;3. 11. 2026;3. 11. 2026;261001;Jana Nováková;;;CZK;;;1776,79;213,21;");
        lines[2].ShouldContain("\"Firma; s.r.o.\";12345679;");
        lines[2].ShouldContain(";413,22;86,78;883,93;106,07;");
        lines[3].ShouldBe("Celkem (2 dokladů);;;;;;;CZK;413,22;86,78;2660,72;319,28;3073,94;406,06;3480,00");
    }

    [Fact]
    public async Task Prazdne_obdobi_je_ZIP_jen_s_prehledem()
    {
        InvoiceExportFile file = await ExportAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 15));

        file.FileName.ShouldBe("doklady-2026-11-01_2026-11-15.zip");
        Entries(file).ShouldBe(["prehled.csv"]);
        Csv(file).Length.ShouldBe(1);
    }

    [Fact]
    public async Task Obdobi_pozpatku_ani_delsi_nez_rok_nejde()
    {
        await Should.ThrowAsync<DomainException>(() => ExportAsync(November30, November1));
        await Should.ThrowAsync<DomainException>(() => ExportAsync(new DateOnly(2025, 1, 1), new DateOnly(2026, 1, 2)));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("@firma", "'@firma")]
    [InlineData("-12,50", "-12,50")]
    [InlineData("Novák", "Novák")]
    public void Vzorec_v_textu_se_v_Excelu_nespusti(string value, string expected) =>
        InvoiceSummaryCsv.Escape(value).ShouldBe(expected);

    private static async Task<InvoiceExportFile> ExportAsync(DateOnly from, DateOnly to, params Invoice[] issued)
    {
        IInvoiceRepository invoices = Substitute.For<IInvoiceRepository>();
        invoices.ListByTaxableSupplyAsync(EnterpriseId, from, to, Arg.Any<CancellationToken>()).Returns(issued);
        IInvoicePdfRenderer pdf = Substitute.For<IInvoicePdfRenderer>();
        pdf.Render(Arg.Any<InvoiceDto>()).Returns(call => Encoding.ASCII.GetBytes("%PDF " + call.Arg<InvoiceDto>().Number));
        ITenantContext tenant = Substitute.For<ITenantContext>();
        tenant.EnterpriseId.Returns(EnterpriseId);

        return await new ExportInvoicesQueryHandler(invoices, pdf, tenant)
            .HandleAsync(new ExportInvoicesQuery(from, to), TestContext.Current.CancellationToken);
    }

    private static string[] Entries(InvoiceExportFile file)
    {
        using ZipArchive zip = new(new MemoryStream(file.Content), ZipArchiveMode.Read);
        return [.. zip.Entries.Select(e => e.FullName)];
    }

    private static string[] Csv(InvoiceExportFile file)
    {
        using ZipArchive zip = new(new MemoryStream(file.Content), ZipArchiveMode.Read);
        using MemoryStream content = new();
        using (Stream entry = zip.GetEntry("prehled.csv")!.Open())
        {
            entry.CopyTo(content);
        }

        byte[] bytes = content.ToArray();
        bytes.Take(3).ShouldBe(Encoding.UTF8.GetPreamble(), "BOM, aby český Excel poznal UTF-8");
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    private static Invoice Issue(long sequence, string buyer, string? companyId, params (decimal Price, decimal VatRate)[] lines)
    {
        Order order = Order.Place(
            EnterpriseId,
            261000 + sequence,
            new string('a', Order.AccessTokenLength),
            companyId is null
                ? CustomerContact.Create(buyer, "kupujici@example.cz")
                : CustomerContact.Create("Jan Novák", "kupujici@example.cz", companyName: buyer, companyId: companyId),
            "cs",
            "CZK",
            [.. lines.Select(l => new OrderLineDraft(Guid.CreateVersion7(), "p", "Voucher", "Voucher", 1, l.Price, l.VatRate))],
            new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero),
            TimeSpan.FromDays(3));
        order.MarkPaid(new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero), Guid.CreateVersion7());

        return Invoice.Issue(
            order,
            new InvoiceParty("Wake Park s.r.o.", "06633633", "CZ06633633", "Pavlovská 585/1, Praha 6"),
            2026,
            sequence,
            new DateOnly(2026, 11, 3),
            new DateOnly(2026, 11, 3));
    }
}
