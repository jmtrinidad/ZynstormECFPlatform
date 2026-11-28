using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace ZynstormECFPlatform.Services.Ri.EasyInvoice;

/// <summary>
/// Gastos menores (e-CF 43) del formato "EasyInvoice": port de
/// <c>EasyInvoice.Reports/Expenses/ExpensePdf.cs</c> (ticket de 72 mm, rama informal electrónica)
/// leyendo el XML firmado. La categoría del gasto no viaja en el e-CF y se omite; el acreedor solo
/// se imprime si el XML trae comprador.
/// </summary>
internal sealed class EasyInvoiceExpensePdf(RiData data, RiCompanyHeader company) : IDocument
{
    public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

    public void Compose(IDocumentContainer container)
    {
        var validUntil = EcfRiTemplateMapper.FormatDate(data.FechaVencimientoSecuencia);
        var paymentMethod = EcfRiTemplateMapper.PaymentTypeLabel(data.TipoPago);
        var itbisLabel = data.Totals.Itbis <= 0
            ? "EXENTO:"
            : (data.Totals.Itbis1Rate == 16m ? "ITBIS 16%:" : "ITBIS 18%:");
        var concept = string.Join("; ", data.Items
            .Select(item => item.Description)
            .Where(description => !string.IsNullOrWhiteSpace(description)));

        container.Page(page =>
        {
            page.ContinuousSize(EasyInvoicePrint.ThermalPageWidth);
            page.MarginLeft(2);
            page.MarginRight(4);
            page.MarginVertical(7);

            page.Content().Column(col =>
            {
                col.Spacing(6);

                col.Item().Column(c =>
                {
                    c.Item().AlignCenter().Text(company.Name.ToUpper()).Bold().FontSize(12);
                    c.Item().AlignCenter().Text($"RNC.: {company.Rnc}").FontSize(8.5f);
                    c.Item().AlignCenter().Text(company.Address).FontSize(8.5f);
                    if (!string.IsNullOrEmpty(company.Phone))
                    {
                        c.Item().AlignCenter().Text($"Tel.: {company.Phone}").FontSize(8.5f);
                    }
                    if (!string.IsNullOrEmpty(company.Whatsapp))
                    {
                        c.Item().AlignCenter().Text($"WA: {company.Whatsapp}").FontSize(8.5f);
                    }

                    c.Item().LineHorizontal(1f);
                    c.Item().PaddingVertical(3).AlignCenter().Text(EasyInvoicePrint.Title(43)).Bold().FontSize(8.5f);
                    c.Item().LineHorizontal(1f);
                });

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn();
                        cols.RelativeColumn();
                    });

                    Row(tb, "eNCF:", data.ENcf);

                    if (!string.IsNullOrEmpty(validUntil))
                    {
                        Row(tb, "VÁLIDO HASTA:", validUntil);
                    }

                    if (!string.IsNullOrEmpty(data.NumeroFacturaInterna))
                    {
                        Row(tb, "GASTO NO:", data.NumeroFacturaInterna);
                    }

                    if (!string.IsNullOrEmpty(paymentMethod))
                    {
                        Row(tb, "MÉTODO PAGO:", paymentMethod);
                    }

                    Row(tb, "FECHA:", data.FechaEmision);
                    Row(tb, "USUARIO:", EcfRiTemplateMapper.CertificationCashier);
                });

                col.Item().LineHorizontal(1f);

                if (!string.IsNullOrEmpty(data.Buyer.Name))
                {
                    col.Item().Table(tb =>
                    {
                        tb.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn();
                            cols.RelativeColumn();
                        });

                        Row(tb, "ACREEDOR:", data.Buyer.Name);
                        if (!string.IsNullOrEmpty(data.Buyer.Document))
                        {
                            Row(tb, "RNC/CÉD:", data.Buyer.Document);
                        }
                    });

                    col.Item().LineHorizontal(1f);
                }

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn();
                        cols.RelativeColumn();
                    });

                    Row(tb, "TIPO:", "INFORMAL");
                });

                col.Item().PaddingVertical(2).Column(c =>
                {
                    c.Item().Text("CONCEPTO:").SemiBold().FontSize(8.5f);
                    c.Item().Text(concept).FontSize(8.5f);
                });

                col.Item().LineHorizontal(1f);

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn();
                        cols.RelativeColumn();
                    });

                    tb.Cell().Text("SUB-TOTAL:").Bold().FontSize(9);
                    tb.Cell().AlignRight().Text(EasyInvoicePrint.Currency(data.Totals.SubTotal)).Bold().FontSize(9);

                    tb.Cell().Text(itbisLabel).Bold().FontSize(9);
                    tb.Cell().AlignRight().Text(data.Totals.Itbis > 0 ? EasyInvoicePrint.Currency(data.Totals.Itbis) : "EXENTO").Bold().FontSize(9);

                    tb.Cell().Text("TOTAL RD$:").Bold().FontSize(11);
                    tb.Cell().AlignRight().Text(EasyInvoicePrint.Currency(data.Totals.Total)).Bold().FontSize(11);
                });

                col.Item().Text("");

                if (!string.IsNullOrEmpty(data.QrUrl))
                {
                    var qr = EasyInvoicePrint.QrPng(data.QrUrl);
                    if (qr is not null)
                    {
                        col.Item().AlignCenter().Width(110).Image(qr);
                    }

                    var (securityCode, signatureDate) = EasyInvoicePrint.Stamp(data);

                    col.Item().AlignCenter().Text(txt =>
                    {
                        txt.Span("Codigo seguridad: ").Bold().FontSize(8);
                        txt.Span(securityCode).FontSize(8);
                    });

                    col.Item().AlignCenter().Text(txt =>
                    {
                        txt.Span("Fecha firma digital: ").Bold().FontSize(8);
                        txt.Span(signatureDate).FontSize(8);
                    });

                    col.Item().Text("");
                }

                col.Item().AlignCenter().Text("REPRESENTACIÓN IMPRESA DEL e-CF").Bold().FontSize(7.5f);
                col.Item().AlignCenter().Text("Comprobante Electrónico Gastos Menores E43").Italic().FontSize(7.5f);

                col.Item().Text("");
                col.Item().AlignCenter().Text("¡Gracias!").Italic().FontSize(8.5f);
            });
        });
    }

    private static void Row(TableDescriptor tb, string label, string value)
    {
        tb.Cell().Text(label).SemiBold().FontSize(8.5f);
        tb.Cell().AlignRight().Text(value).FontSize(8.5f);
    }
}
