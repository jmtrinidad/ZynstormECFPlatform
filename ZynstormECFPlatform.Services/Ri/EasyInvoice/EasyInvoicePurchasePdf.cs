using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ZynstormECFPlatform.Services.Ri.EasyInvoice;

/// <summary>
/// Comprobante de compras (e-CF 41) del formato "EasyInvoice": port de
/// <c>EasyInvoice.Reports/Purchases/PurchasePdf.cs</c> (hoja carta, rama informal electrónica)
/// leyendo el XML firmado. En el 41 el EMISOR es la empresa que compra y el nodo COMPRADOR es el
/// suplidor informal.
/// </summary>
internal sealed class EasyInvoicePurchasePdf(RiData data, RiCompanyHeader company) : IDocument
{
    public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

    public void Compose(IDocumentContainer container)
    {
        var isCredit = EasyInvoicePrint.IsCredit(data);
        var validUntil = EcfRiTemplateMapper.FormatDate(data.FechaVencimientoSecuencia);
        var discount = data.Items.Sum(item => item.Discount);
        var isrRetention = data.Totals.IsrRetencion;
        var itbisRetention = data.Totals.ItbisRetenido;
        var isrRate = data.Totals.SubTotal > 0 ? isrRetention / data.Totals.SubTotal * 100m : 0m;
        // EasyInvoice siempre tiene código de producto; si el XML no trae CodigoItem la columna se
        // omite para que los montos no se partan en dos líneas.
        var showCode = data.Items.Exists(item => !string.IsNullOrWhiteSpace(item.Code));

        container.Page(page =>
        {
            page.Size(PageSizes.Letter);
            page.Margin(30);

            page.Header().Column(col =>
            {
                col.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(company.Name.ToUpper()).Bold().FontSize(12).FontColor("#1A365D");
                        c.Item().Text($"RNC: {company.Rnc}").FontSize(8).FontColor("#4A5568");
                        c.Item().Text(company.Address).FontSize(8).FontColor("#4A5568");
                        if (!string.IsNullOrEmpty(company.Phone))
                        {
                            c.Item().Text($"Tel: {company.Phone}").FontSize(8).FontColor("#4A5568");
                        }
                    });

                    row.RelativeItem().AlignRight().Column(c =>
                    {
                        c.Item().Text(EasyInvoicePrint.Title(41)).Bold().FontSize(11).FontColor("#2B6CB0");
                        if (!string.IsNullOrEmpty(data.NumeroFacturaInterna))
                        {
                            c.Item().Text($"COMPRA NO: {data.NumeroFacturaInterna}").Bold().FontSize(9);
                        }
                        c.Item().Text($"Fecha: {data.FechaEmision}").FontSize(8);
                        c.Item().Text($"Usuario: {EcfRiTemplateMapper.CertificationCashier}").FontSize(8);
                    });
                });

                col.Item().PaddingVertical(8).LineHorizontal(1f).LineColor("#E2E8F0");
            });

            page.Content().Column(col =>
            {
                col.Spacing(12);

                col.Item().Row(row =>
                {
                    row.RelativeItem().Border(0.5f).BorderColor("#E2E8F0").Background("#F7FAFC").Padding(8).Column(c =>
                    {
                        c.Item().Text("SUPLIDOR").Bold().FontSize(8).FontColor("#4A5568");
                        c.Item().Text(data.Buyer.Name).Bold().FontSize(10).FontColor("#1A365D");
                        c.Item().Text($"RNC/CÉD: {(string.IsNullOrEmpty(data.Buyer.Document) ? EasyInvoicePrint.NotAvailable : data.Buyer.Document)}").FontSize(8);
                    });

                    row.ConstantItem(15);

                    row.RelativeItem().Border(0.5f).BorderColor("#E2E8F0").Background("#F7FAFC").Padding(8).Column(c =>
                    {
                        c.Item().Text("DETALLES DE FACTURACIÓN").Bold().FontSize(8).FontColor("#4A5568");
                        c.Item().Text($"Método de Pago: {(isCredit ? "Crédito" : "Contado")}").FontSize(8);
                        c.Item().Text($"Condición de Pago: {(isCredit ? "CRÉDITO" : "CONTADO")}").FontSize(8);
                        c.Item().Text($"eNCF: {(string.IsNullOrEmpty(data.ENcf) ? EasyInvoicePrint.NotAvailable : data.ENcf)}").Bold().FontSize(8);
                        c.Item().Text($"VALIDO HASTA: {(string.IsNullOrEmpty(validUntil) ? EasyInvoicePrint.NotAvailable : validUntil)}").FontSize(8);
                    });
                });

                col.Item().Table(tb =>
                {
                    tb.ColumnsDefinition(columns =>
                    {
                        if (showCode)
                        {
                            columns.ConstantColumn(54);    // Código
                        }
                        columns.RelativeColumn(2.8f);  // Descripción
                        columns.RelativeColumn(0.8f);  // Cantidad
                        columns.RelativeColumn(0.9f);  // Medida
                        columns.RelativeColumn(1.2f);  // Costo unitario
                        columns.RelativeColumn(0.9f);  // DESC.%
                        columns.RelativeColumn(1.0f);  // DESC.
                        columns.RelativeColumn(0.9f);  // ITBIS%
                        columns.RelativeColumn(1.2f);  // ITBIS (montos de 4 cifras sin partirse)
                        columns.RelativeColumn(1.2f);  // Total
                    });

                    tb.Header(header =>
                    {
                        if (showCode)
                        {
                            header.Cell().Background("#2B6CB0").Padding(4).Text("COD").Bold().FontColor("#FFFFFF").FontSize(7.5f);
                        }

                        foreach (var title in new[] { "DESCRIPCIÓN", "CANT.", "MEDIDA", "COSTO UNIT.", "DESC.%", "DESC.", "ITBIS%", "ITBIS" })
                        {
                            header.Cell().Background("#2B6CB0").Padding(4).Text(title).Bold().FontColor("#FFFFFF").FontSize(7.5f);
                        }
                        header.Cell().Background("#2B6CB0").Padding(4).AlignRight().Text("TOTAL").Bold().FontColor("#FFFFFF").FontSize(7.5f);
                    });

                    foreach (var item in data.Items)
                    {
                        var rate = EasyInvoicePrint.ItbisRate(item, data.Totals);
                        var itbis = EasyInvoicePrint.ItemItbis(item, data.Totals);
                        var gross = item.Price * item.Quantity;
                        var discountRate = gross > 0 ? item.Discount / gross * 100m : 0m;

                        if (showCode)
                        {
                            Cell(tb).Text(item.Code).FontSize(7.5f);
                        }

                        Cell(tb).Text(item.Description).FontSize(7.5f);
                        Cell(tb).Text($"{item.Quantity:F2}").FontSize(7.5f);
                        Cell(tb).Text(EasyInvoicePrint.MeasureCode(item.UnidadMedida)).FontSize(7.5f);
                        Cell(tb).Text(EasyInvoicePrint.Currency(item.Price)).FontSize(7.5f);
                        Cell(tb).Text($"{discountRate:0.##}%").FontSize(7.5f);
                        Cell(tb).Text(EasyInvoicePrint.Currency(item.Discount)).FontSize(7.5f);
                        Cell(tb).Text($"{rate:0.##}%").FontSize(7.5f);
                        Cell(tb).Text(EasyInvoicePrint.Currency(itbis)).FontSize(7.5f);
                        tb.Cell().AlignRight().BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4).Text(EasyInvoicePrint.Currency(item.Amount + itbis)).FontSize(7.5f);
                    }
                });

                col.Item().Row(row =>
                {
                    row.RelativeItem();
                    row.ConstantItem(40);

                    row.RelativeItem(0.8f).Column(totalsCol =>
                    {
                        totalsCol.Spacing(3);

                        TotalRow(totalsCol, "Sub-Total:", EasyInvoicePrint.Currency(data.Totals.SubTotal));

                        if (discount > 0)
                        {
                            TotalRow(totalsCol, "Descuento:", "-" + EasyInvoicePrint.Currency(discount));
                        }

                        TotalRow(totalsCol, "ITBIS:", EasyInvoicePrint.Currency(data.Totals.Itbis));
                        TotalRow(totalsCol, $"Retención ISR ({isrRate:0.0}%):", $"{(isrRetention > 0 ? "-" : "")}{EasyInvoicePrint.Currency(isrRetention)}");

                        // El MontoTotal del XML no resta las retenciones: el ITBIS retenido también se
                        // muestra para que el Total Neto cuadre a la vista.
                        if (itbisRetention > 0)
                        {
                            TotalRow(totalsCol, "Retención ITBIS:", "-" + EasyInvoicePrint.Currency(itbisRetention));
                        }

                        totalsCol.Item().LineHorizontal(0.5f).LineColor("#E2E8F0");

                        var finalTotal = data.Totals.Total - isrRetention - itbisRetention;
                        totalsCol.Item().Row(r =>
                        {
                            r.RelativeItem().Text("Total Neto RD$:").Bold().FontSize(10).FontColor("#1A365D");
                            r.RelativeItem().AlignRight().Text(EasyInvoicePrint.Currency(finalTotal)).Bold().FontSize(10).FontColor("#1A365D");
                        });
                    });
                });

                if (!string.IsNullOrEmpty(data.QrUrl))
                {
                    var qr = EasyInvoicePrint.QrPng(data.QrUrl);
                    if (qr is not null)
                    {
                        col.Item().PaddingTop(8).AlignCenter().Width(110).Image(qr);
                    }

                    var (securityCode, signatureDate) = EasyInvoicePrint.Stamp(data);

                    col.Item().AlignCenter().Text(txt =>
                    {
                        txt.Span("Codigo seguridad: ").Bold().FontSize(8).FontColor("#718096");
                        txt.Span(securityCode).FontSize(8).FontColor("#718096");
                    });

                    col.Item().AlignCenter().Text(txt =>
                    {
                        txt.Span("Fecha firma digital: ").Bold().FontSize(8).FontColor("#718096");
                        txt.Span(signatureDate).FontSize(8).FontColor("#718096");
                    });
                }

                col.Item().PaddingTop(8).AlignCenter().Text("REPRESENTACION IMPRESA DEL e-CF").Bold().FontSize(8).FontColor("#718096");
                col.Item().AlignCenter().Text("Comprobante de compra de bienes/servicios informales").Italic().FontSize(7.5f).FontColor("#718096");
            });

            page.Footer().AlignCenter().Text(t =>
            {
                t.Span("Pág. ").FontSize(7).FontColor("#A0AEC0");
                t.CurrentPageNumber().FontSize(7).FontColor("#A0AEC0");
                t.Span(" de ").FontSize(7).FontColor("#A0AEC0");
                t.TotalPages().FontSize(7).FontColor("#A0AEC0");
            });
        });
    }

    private static IContainer Cell(TableDescriptor tb) =>
        tb.Cell().BorderBottom(0.5f).BorderColor("#E2E8F0").Padding(4);

    private static void TotalRow(ColumnDescriptor col, string label, string value) =>
        col.Item().Row(r =>
        {
            r.RelativeItem().Text(label).FontSize(7.5f);
            r.RelativeItem().AlignRight().Text(value).FontSize(7.5f);
        });
}
